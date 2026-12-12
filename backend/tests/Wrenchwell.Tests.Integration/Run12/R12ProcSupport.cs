using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1d QA helpers (the procedure library and training: SAF-16, SAF-17, SAF-19 to SAF-22, SAF-34, SAF-35; Addendum S6 to S9, S15, S27,
/// S28; forks F503, F515 to F520, F540, F548), written red first, on the SHIPPED energy control pack (safety_energy_control.pack.json, R1b)
/// switched on at Plant 1 (x.South) with its notice confirmed. Synthetic data only. Reuses R12Pack and R12Rec (R1b, R1c), R2Pack, R3Sig, R4P, R5
/// and R9Clk (ONE mutable clock). QA seams assumed (each lives here once; the Developer honours them or raises them):
/// P1. Procedures: POST /procedures {title, identifier, kind (energy_control_procedure), form (structured | attached), siteId, intendedUse?}
///     (X-Client-Operation-Id; documents.create + pack_records.create at the site) answers 201 {id = the document id, headerRecordId, revisionNo 1,
///     ...}: one register document of the kind (approval_required true from the kind, document_kind_code set), its controlled register row at the
///     site, DRAFT revision 1 and the header pack record of type energy_control_procedure linked to the revision. The attached form is the same
///     route as multipart/form-data (the same fields as form values plus the file part "file"). The same operation id again answers 200 with the
///     same ids. GET /procedures answers {items} (identifier, title, currentRevisionNo); GET /procedures/{documentId} answers {id, identifier,
///     title, kind, revisions[{revisionNo, state, headerRecordId, effectiveDate, approvedBy, createdBy, minorEdit, revisionNote}], header, entries,
///     links}. POST /procedures/{documentId}/revisions {revisionNote, minorEdit} (X-Client-Operation-Id) answers 201 {revisionNo, headerRecordId}:
///     a draft copying the header fields and the active entries of the latest approved revision; note 3 to 500 characters (422
///     revision_note_required).
/// P2. The header is edited through the pack record routes (PATCH /pack-records/{id} {fields, rowVersion}; entries POST /pack-records/{id}/entries,
///     R12Rec E3). Header field codes are the shipped layout's (identifier, intended_use, equipment_covered, form, approver, the six sections);
///     entry kinds energy_source {energy_type, magnitude} and isolation_point {code, energy_type, location_text, device, lock_capability}.
/// P3. Approval: POST /documents/{id}/revisions/{n}/approve (existing route, documents.approve, X-Client-Operation-Id) with the body {meaning,
///     password (also sent as credential), noRetraining {reason}?} runs the signing ceremony for a document of a kind with a signature meaning
///     (password at the simple level), writes ONE app.record_signature (subject_kind document_revision, document_revision_id, 32-byte hash),
///     approves the revision (effective_date = the approval's site-local date on IClock), supersedes the earlier approved one, locks the header
///     (status locked, locked_at, locked_by_signature_id = the signature), and creates the retraining tasks (P6) in one transaction. The
///     required-at-certify check of the header runs first: 422 required_fields_missing "Complete these sections before approval: c." (F503). The
///     author approving is 409 document_approver_must_differ (F516). A second approval loses with 409 (revision_not_pending or the existing
///     document_revision_already_approved).
/// P4. Links with type and location: POST /documents/{id}/links {targetKind asset, targetId, linkType (common | specific), locationText} (existing
///     route); the link view and assets.documentlink.added carry linkType and locationText. GET /assets/no-procedure?siteId= (assets.view) answers
///     {items[{assetId, name, siteId, flaggedBy, flaggedAt}], count}: assets flagged safety.lockout_required with no live link to a procedure-kind
///     document and no locked, not-withdrawn (effective overlay) energy_exception on the asset.
/// P5. Pins (F519): a work order on an asset linked to a procedure gets one loto safety item for the procedure at creation (document_revision_id
///     unset, "will be pinned when you acknowledge"); POST /work-orders/{id}/safety-ack pins it to the revision in force and writes
///     assets.documentpin.moved (new_value carries work_order_id, old_revision_no (null when unpinned) and new_revision_no); the acknowledgment
///     answer carries the banner text; the snapshot stores revisionNo and effectiveDate. The work order view's loto item adds documentId,
///     revisionNo, effectiveDate and newerRevisionExists (approved revisions only). A safety item saved (PUT safety-items) on a superseded revision is 422 revision_superseded. The Worker job
///     ProcedureRevisionNoticeJob (static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken)) notifies the site's Supervisor/Approver
///     users with notification type procedure_newer_revision once per started work order and revision, audited
///     assets.documentpin.supervisor_notified.
/// P6. Retraining (F511): at approval (no waiver) one open review task per active holder of a qualification scoped to the document (role
///     authorized or affected, any revision): subject_kind pack_record (the revision's header), assignee_user_id the person; audited
///     identity.retrainingtask.created. GET /retraining-tasks?documentId= answers {items[{id, userId, documentId, revisionNo, dueOn, state,
///     triggerKind, reason}]}; POST /retraining-tasks {userIds, documentId, triggerKind, reason} (pack_records.create) answers 201 {items}; POST
///     /retraining-tasks/{id}/complete {trainerUserId | trainerName, trainedOn, revisionNo?} (qualifications.create) answers 200 {qualificationId,
///     ...} and writes the scoped qualification; POST /retraining-tasks/{id}/cancel {reason}. The waiver is stored on the revision
///     (retraining_waived_reason, retraining_waived_by) and audited assets.documentrevision.retraining_waived.
/// P7. Point of work: GET /scan/resolve adds procedures[{documentId, identifier, title, revisionNo, effectiveDate, newerRevisionApproved}];
///     GET /documents/{id}/revisions/{n}/print[?workOrderId=] (documents.view) answers the print data {identifier, title, revisionNo,
///     effectiveDate, energySources[], isolationPoints[], sections{}, banner} and writes assets.documentrevision.printed; GET
///     /documents/{id}/revisions/{n}/export answers application/pdf and writes assets.documentrevision.exported (no file when its audit fails).
///     The mobile change feed's work_order detail carries, on each loto safety item, revisionNo, effectiveDate, newerRevisionApproved and syncedAt.
/// P8. Training records: GET /qualifications/{id}/certificate (qualifications.view) answers {employeeName, roleCode, procedureIdentifier,
///     procedureTitle, revisionNo, issuedOn, trainerName, evidenceName, heading "Training record"} and writes identity.qualification.certificate_printed.
///     A role code outside authorized, affected, other is 422 role_code_invalid.
/// P9. Authorization warnings (F540): the assignment of a work order on a lockout-required asset answers 409 qualification_warning naming the
///     code not_authorized (or retraining_due, lockout_no_procedure) and the text, until a reason is given; the start answers 200 with warnings[]
///     (never a block); every warning shown writes identity.qualificationwarning.shown (check_at, codes) in its own transaction. GET
///     /qualifications/warnings?siteId&amp;from&amp;to (qualifications.view at the site) answers {items[{shownAt, userId, workOrderId, documentId,
///     codes, checkAt, acknowledged, overrideReason}]}.
/// P10. Time: R9Clk.Now drives the API at the entries' fixed 2027 dates (America/Chicago); regulated timestamps are the database clock.
/// </summary>
public static class R12Proc
{
    public const string ApiV1 = R2Pack.V1;
    public const string Procedures = ApiV1 + "/procedures";
    public const string Documents = ApiV1 + "/documents";
    public const string Retraining = ApiV1 + "/retraining-tasks";
    public const string WorkOrders = ApiV1 + "/work-orders";
    public const string Kind = "energy_control_procedure";
    public const string LockoutFlag = "safety.lockout_required";

    // events (spec 7; F516 existing names)
    public const string RevApproved = "assets.documentrevision.approved";
    public const string RevDrafted = "assets.documentrevision.drafted";
    public const string RevSigned = "assets.documentrevision.signed";
    public const string RetrainingWaived = "assets.documentrevision.retraining_waived";
    public const string Printed = "assets.documentrevision.printed";
    public const string Exported = "assets.documentrevision.exported";
    public const string PinMoved = "assets.documentpin.moved";
    public const string SupervisorNotified = "assets.documentpin.supervisor_notified";
    public const string DocLinkAdded = "assets.documentlink.added";
    public const string TaskCreated = "identity.retrainingtask.created";
    public const string TaskCompleted = "identity.retrainingtask.completed";
    public const string TaskCancelled = "identity.retrainingtask.cancelled";
    public const string CertificatePrinted = "identity.qualification.certificate_printed";
    public const string WarningShown = "identity.qualificationwarning.shown";
    public const string PackRecordUpdated = "records.packrecord.updated";

    // codes and texts
    public const string ApproverMustDiffer = "document_approver_must_differ";
    public const string RevisionNoteRequired = "revision_note_required";
    public const string WaiverReasonRequired = "retraining_reason_required";
    public const string Superseded = "revision_superseded";
    public const string FieldRefInvalid = "field_ref_invalid";
    public const string TrainingMismatch = "training_revision_mismatch";
    public const string RoleCodeInvalid = "role_code_invalid";
    public const string QualWarning = "qualification_warning";
    public const string NotAuthorized = "not_authorized";
    public const string RetrainingDue = "retraining_due";
    public const string LockoutNoProcedure = "lockout_no_procedure";
    public const string NewerNotice = "procedure_newer_revision";

    public static readonly string[] Sections = ["shutdown_steps", "isolation_steps", "device_steps", "stored_energy_steps", "verification_steps", "release_steps"];

    // the entries' fixed dates (America/Chicago; CST until 2027-03-14, CDT after)
    public static readonly DateTimeOffset Feb2 = R5.Chi(2027, 2, 2, 9);
    public static readonly DateTimeOffset Mar1 = R5.Chi(2027, 3, 1, 9);
    public static readonly DateTimeOffset Apr1 = R5.Chi(2027, 4, 1, 9);
    public static readonly DateTimeOffset Apr10 = R5.Chi(2027, 4, 10, 9);
    public static readonly DateTimeOffset Apr12 = R5.Chi(2027, 4, 12, 9);
    public static readonly DateTimeOffset Apr13 = R5.Chi(2027, 4, 13, 8, 5);
    public static readonly DateTimeOffset Apr14 = R5.Chi(2027, 4, 14, 8, 10);
    public static readonly DateTimeOffset Apr20 = R5.Chi(2027, 4, 20, 9);
    public static readonly DateTimeOffset Apr21 = R5.Chi(2027, 4, 21, 9);
    public static readonly DateTimeOffset May2 = R5.Chi(2027, 5, 2, 9);
    public static readonly DateTimeOffset May3 = R5.Chi(2027, 5, 3, 9);

    // ------------------------------------------------------------------------------------------- the organization

    /// <summary>The library organization: Marcus Webb the author, Dana Whitfield the approver, Luis Ortega a technician (all at Plant 1 = South), Press 3.</summary>
    public sealed record Lib(R9Calc.Ctx X, R2Pack.Person Marcus, R2Pack.Person Dana, R2Pack.Person Luis, Guid Press3);

    public static readonly string[] AuthorVerbs = ["documents.view", "documents.create", "documents.edit", "pack_records.view", "pack_records.create", "pack_records.edit"];
    public static readonly string[] ApproverVerbs = ["documents.view", "documents.approve", "pack_records.view"];

    /// <summary>A fresh organization at <paramref name="at"/> with the shipped energy control pack on at Plant 1, Marcus, Dana, Luis and Press 3.</summary>
    public static async Task<Lib> LibAsync(TestDatabase fx, string key, DateTimeOffset? at = null)
    {
        // Register REG-R12-04 (Developer set-up correction, R1d build): a custom role's permissions take effect at the instant they are granted
        // (role_permission.effective_from is the API clock), and ApprovedAsync drafts one day before its first approval instant; so the
        // organization, its people and Press 3 are made SetUpLeadDays before at, and the clock then returns to at (no assertion changes).
        var start = at ?? Mar1;
        var x = await R12Pack.OrgAsync(fx, "rd-" + key, start.AddDays(-SetUpLeadDays));
        await R12Rec.ShippedOnAsync(fx, x);
        var marcus = await R4P.PersonAsync(fx, x, "Marcus", [x.South], AuthorVerbs);
        var dana = await R4P.PersonAsync(fx, x, "Dana", [x.South], ApproverVerbs);
        var luis = await R2Pack.BaselinePersonAsync(fx, x, BaselineRoles.Technician, "Luis", x.South);
        var press = await R2Pack.AssetAsync(fx, x, x.South, "Press 3", "PR3");
        Now = start;
        return new Lib(x, marcus, dana, luis, press);
    }

    /// <summary>REG-R12-04: the days the set-up runs before the test's first instant (ApprovedAsync drafts one day before; two leaves a margin).</summary>
    public const int SetUpLeadDays = 2;

    // ------------------------------------------------------------------------------------------- procedures (P1, P2)

    public static Dictionary<string, object?> ProcBody(Guid site, string identifier, string form = "structured", string? intendedUse = "Hydraulic press 3 service") => new()
    {
        ["title"] = identifier + " press lockout", ["identifier"] = identifier, ["kind"] = Kind, ["form"] = form, ["siteId"] = site, ["intendedUse"] = intendedUse,
    };

    public static Task<HttpResponseMessage> CreateAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, Procedures, body, op);

    /// <summary>The attached form (P1): multipart with the fields and a small PDF part "file".</summary>
    public static async Task<HttpResponseMessage> CreateAttachedAsync(ApiClient c, Guid site, string identifier, string intendedUse)
    {
        var form = R5Records.Form("procedure.pdf", "application/pdf", R5Records.Pdf(identifier + " attached procedure " + Hex(6)), new Dictionary<string, string?>
        {
            ["title"] = identifier + " compressor lockout", ["identifier"] = identifier, ["kind"] = Kind, ["form"] = "attached", ["siteId"] = site.ToString(), ["intendedUse"] = intendedUse,
        });
        using (ApiClient.FlowScope(ApiClient.Op(Guid.NewGuid().ToString(), R9Calc.OpHeader))) // FX13b-7: never the shared Headers
        {
            return await c.PostAsync(Procedures, form);
        }
    }

    public sealed record Proc(Guid Doc, Guid Header);

    public static async Task<Proc> CreateOkAsync(ApiClient c, Guid site, string identifier, string what = "create the procedure")
    {
        var made = await R12Rec.CreatedAsync(await CreateAsync(c, ProcBody(site, identifier)), what);
        var doc = R9Calc.Id(made);
        return new Proc(doc, R9Calc.G(made, "headerRecordId") ?? await HeaderAsync(c, doc, 1));
    }

    public static async Task<JsonObject> ProcAsync(ApiClient c, Guid doc) => await R9Calc.OkAsync(await c.GetAsync($"{Procedures}/{doc}"), $"GET procedure {doc}");

    public static JsonObject[] Revisions(JsonObject proc) => proc["revisions"] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    public static JsonObject Rev(JsonObject proc, int n) =>
        Revisions(proc).SingleOrDefault(r => (int?)r["revisionNo"] == n) ?? throw new InvalidOperationException($"revision {n} in {proc.ToJsonString()}");

    /// <summary>The header pack record of revision <paramref name="n"/> (P1 revisions[].headerRecordId).</summary>
    public static async Task<Guid> HeaderAsync(ApiClient c, Guid doc, int n)
    {
        var rev = Rev(await ProcAsync(c, doc), n);
        return R9Calc.G(rev, "headerRecordId") ?? throw new InvalidOperationException($"revision {n} names its header: {rev.ToJsonString()}");
    }

    /// <summary>The complete header fields of LOTO-PRESS-3 (P2), the approver field naming <paramref name="approver"/>.</summary>
    public static Dictionary<string, object?> HeaderFields(string identifier, Guid approver, Action<Dictionary<string, object?>>? change = null)
    {
        var f = new Dictionary<string, object?>
        {
            ["identifier"] = identifier, ["intended_use"] = "Hydraulic press 3 service", ["equipment_covered"] = "Hydraulic presses, press room bay 3", ["form"] = "structured",
            ["approver"] = approver.ToString(),
        };
        foreach (var s in Sections) f[s] = $"{s} written by the licensee's safety person (QA synthetic)";
        change?.Invoke(f);
        return f;
    }

    public static async Task<HttpResponseMessage> PatchHeaderAsync(ApiClient c, Guid header, Dictionary<string, object?> fields)
    {
        var seen = await R2Pack.GetAsync(c, header);
        return await R2Pack.PatchAsync(c, header, fields, R2Pack.RowVersion(seen));
    }

    public static Task<HttpResponseMessage> EnergySourceAsync(ApiClient c, Guid header, string type = "hydraulic", string magnitude = "2000 psi") =>
        R12Rec.EntryAsync(c, header, R12Rec.EntryBody("energy_source", new() { ["energy_type"] = type, ["magnitude"] = magnitude }));

    public static Task<HttpResponseMessage> PointAsync(ApiClient c, Guid header, string code, string energy, string location, string device, string capability = "lockable") =>
        R12Rec.EntryAsync(c, header, R12Rec.EntryBody("isolation_point", new()
        {
            ["code"] = code, ["energy_type"] = energy, ["location_text"] = location, ["device"] = device, ["lock_capability"] = capability,
        }));

    /// <summary>AC1 of SAF-16: the header filled (all sections unless <paramref name="change"/> says otherwise), one energy source, IP-1 and IP-2.</summary>
    public static async Task CompleteAsync(Lib l, Proc p, string identifier, Action<Dictionary<string, object?>>? change = null)
    {
        await R9Calc.OkAsync(await PatchHeaderAsync(l.Marcus.Client, p.Header, HeaderFields(identifier, l.Dana.Id, change)), "Marcus fills the header");
        await R12Rec.CreatedAsync(await EnergySourceAsync(l.Marcus.Client, p.Header), "energy source hydraulic 2000 psi");
        await R12Rec.CreatedAsync(await PointAsync(l.Marcus.Client, p.Header, "IP-1", "electrical", "Press 3 disconnect, east wall", "Electrical disconnect"), "IP-1");
        await R12Rec.CreatedAsync(await PointAsync(l.Marcus.Client, p.Header, "IP-2", "hydraulic", "Press 3 pump skid", "Hydraulic isolation valve"), "IP-2");
    }

    public static Dictionary<string, object?> ApproveBody(TestDatabase fx, string? waiver = null, string meaning = "approved") => new()
    {
        ["meaning"] = meaning, ["password"] = fx.Password, ["credential"] = fx.Password,
        ["noRetraining"] = waiver is null ? null : new Dictionary<string, object?> { ["reason"] = waiver },
    };

    public static Task<HttpResponseMessage> ApproveAsync(TestDatabase fx, ApiClient c, Guid doc, int n, string? waiver = null, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{Documents}/{doc}/revisions/{n}/approve", ApproveBody(fx, waiver), op);

    public static Task<HttpResponseMessage> NewRevisionAsync(ApiClient c, Guid doc, string? note, bool minor = false, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{Procedures}/{doc}/revisions", new Dictionary<string, object?> { ["revisionNote"] = note, ["minorEdit"] = minor }, op);

    /// <summary>
    /// LOTO-PRESS-3 created and completed by Marcus, revision 1 approved by Dana at <paramref name="approvals"/>[0], then each later revision drafted
    /// by Marcus (one day before) and approved by Dana at the next instant. Returns the document and the header of every revision (index n - 1).
    /// </summary>
    public static async Task<(Guid Doc, List<Guid> Headers)> ApprovedAsync(TestDatabase fx, Lib l, string identifier, params DateTimeOffset[] approvals)
    {
        Now = approvals[0].AddDays(-1);
        var p = await CreateOkAsync(l.Marcus.Client, l.X.South, identifier);
        await CompleteAsync(l, p, identifier);
        var headers = new List<Guid> { p.Header };
        for (var i = 0; i < approvals.Length; i++)
        {
            if (i > 0)
            {
                Now = approvals[i].AddDays(-1);
                var made = await R12Rec.CreatedAsync(await NewRevisionAsync(l.Marcus.Client, p.Doc, $"Revision {i + 1}: QA change {Hex(4)}"), $"Marcus drafts revision {i + 1}");
                headers.Add(R9Calc.G(made, "headerRecordId") ?? await HeaderAsync(l.Marcus.Client, p.Doc, i + 1));
            }

            Now = approvals[i];
            await R9Calc.OkAsync(await ApproveAsync(fx, l.Dana.Client, p.Doc, i + 1), $"Dana approves revision {i + 1}");
        }

        return (p.Doc, headers);
    }

    /// <summary>Marcus drafts revision n + 1 (the copy of the latest approved one) at <see cref="R9Clk.Now"/>; its number and header.</summary>
    public static async Task<(int No, Guid Header)> DraftAsync(Lib l, Guid doc, string note = "QA change for the next revision", bool minor = false)
    {
        var made = await R12Rec.CreatedAsync(await NewRevisionAsync(l.Marcus.Client, doc, note, minor), "Marcus drafts the next revision");
        var no = (int?)made["revisionNo"] ?? Revisions(await ProcAsync(l.Marcus.Client, doc)).Max(r => (int)r["revisionNo"]!);
        return (no, R9Calc.G(made, "headerRecordId") ?? await HeaderAsync(l.Marcus.Client, doc, no));
    }

    // ------------------------------------------------------------------------------------------- database truth

    public static Task<Guid> RevisionIdAsync(TestDatabase fx, Guid org, Guid doc, int n) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.document_revision WHERE document_id = @d AND revision_no = @n", ("d", doc), ("n", n)));

    /// <summary>"state|approved_by|effective_date|minor_edit|waived_reason|waived_by" of a revision.</summary>
    public static async Task<string> RevRowAsync(TestDatabase fx, Guid org, Guid doc, int n)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT state, coalesce(approved_by::text, ''), coalesce(effective_date::text, ''), minor_edit::text, coalesce(retraining_waived_reason, ''), coalesce(retraining_waived_by::text, '')
            FROM app.document_revision WHERE document_id = @d AND revision_no = @n
            """, ("d", doc), ("n", n)));
        Assert.True(rows.Count == 1, $"revision {n} of {doc} exists");
        return rows[0];
    }

    public static Task<long> SignaturesOfAsync(TestDatabase fx, Guid org, Guid doc) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.record_signature s JOIN app.document_revision r ON r.id = s.document_revision_id WHERE r.document_id = @d
            """, ("d", doc));

    public static Task<long> TasksAsync(TestDatabase fx, Guid org, Guid header, string state = "open") =>
        fx.CountAsync(org, "SELECT count(*) FROM app.review_task WHERE subject_kind = 'pack_record' AND subject_id = @h AND state = @s AND assignee_user_id IS NOT NULL",
            ("h", header), ("s", state));

    public static Task<List<string>> TaskUsersAsync(TestDatabase fx, Guid org, Guid header) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT assignee_user_id::text FROM app.review_task WHERE subject_kind = 'pack_record' AND subject_id = @h AND state = 'open' ORDER BY 1",
            ("h", header)));

    // ------------------------------------------------------------------------------------------- links and flags (P4)

    public static Task<HttpResponseMessage> LinkAssetAsync(ApiClient c, Guid doc, Guid asset, string linkType = "specific", string? location = "Press room, bay 3") =>
        R9Calc.OpPostAsync(c, $"{Documents}/{doc}/links", new Dictionary<string, object?>
        {
            ["targetKind"] = "asset", ["targetId"] = asset, ["linkType"] = linkType, ["locationText"] = location,
        });

    public static async Task<Guid[]> NoProcedureAsync(ApiClient c, Guid site) =>
        [.. (await R9Calc.ListAsync(c, $"{ApiV1}/assets/no-procedure?siteId={site}")).Select(r => R9Calc.G(r, "assetId") ?? Guid.Empty)];

    public static async Task FlagAsync(ApiClient c, Guid asset, string what = "flag lockout required") =>
        await R9Calc.OkAsync(await R4P.AssetFlagAsync(c, asset, LockoutFlag, "Lockout required (QA)"), what);

    // ------------------------------------------------------------------------------------------- work orders (P5, P9)

    /// <summary>A draft corrective work order on <paramref name="asset"/> (at the asset's location) by administrator A, backdated 800 days (Run 4 A4).</summary>
    public static async Task<Guid> OrderOnAsync(TestDatabase fx, R9Calc.Ctx x, Guid asset, string title = "Replace platen seal on press 3")
    {
        var location = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT location_id FROM app.asset WHERE id = @a", ("a", asset)));
        var body = new Dictionary<string, object?>
        {
            ["id"] = null, ["title"] = title, ["description"] = "Synthetic QA order (Run 12 R1d)",
            ["typeId"] = await fx.ListValueAsync(x.Org, "Work order type", "corrective"), ["priorityId"] = await fx.ListValueAsync(x.Org, "Work order priority", "routine"),
            ["locationId"] = location, ["assetIds"] = new[] { asset }, ["dueDate"] = null, ["estimatedHours"] = null, ["estimatedCost"] = null,
            ["contactUserId"] = null, ["plannedWork"] = null, ["occurredAt"] = null, ["lateReason"] = null,
        };
        var wo = R9Calc.Id(await R9Calc.OkAsync(await x.AdminA.PostAsync(WorkOrders, body), "create the work order on the asset"));
        await R1b.BackdateOrderAsync(fx, wo, 800);
        return wo;
    }

    public static async Task<JsonObject> ViewAsync(ApiClient c, Guid wo) => await R9Calc.OkAsync(await c.GetAsync($"{WorkOrders}/{wo}"), "GET work order");

    public static async Task<HttpResponseMessage> MoveAsync(ApiClient c, Guid wo, string transition, string? gateReason = null, string? op = null)
    {
        var rv = (int)(await ViewAsync(c, wo))["rowVersion"]!;
        return await R9Calc.OpPostAsync(c, $"{WorkOrders}/{wo}/transitions", new Dictionary<string, object?>
        {
            ["transition"] = transition, ["rowVersion"] = rv, ["reasonId"] = null, ["reasonText"] = null, ["occurredAt"] = null, ["lateReason"] = null,
            ["scheduledStart"] = null, ["gateReason"] = gateReason,
        }, op);
    }

    public static Task<HttpResponseMessage> AckAsync(ApiClient c, Guid wo, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{WorkOrders}/{wo}/safety-ack", new Dictionary<string, object?> { ["occurredAt"] = null }, op);

    public static Task<HttpResponseMessage> AssignAsync(ApiClient c, Guid wo, Guid user, bool ack = false, string? reason = null) =>
        c.PostAsync($"{WorkOrders}/{wo}/assignments", new { userIds = new[] { user }, teamId = (Guid?)null, acknowledgeWarnings = ack, reason });

    /// <summary>The live loto safety items of the order (database truth): "id|document_revision_id".</summary>
    public static Task<List<string>> LotoRowsAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text, coalesce(document_revision_id::text, '') FROM app.work_order_safety_item WHERE work_order_id = @w AND kind = 'loto' AND removed_at IS NULL ORDER BY sequence",
            ("w", wo)));

    public static async Task<Guid?> PinAsync(TestDatabase fx, Guid org, Guid wo)
    {
        var rows = await LotoRowsAsync(fx, org, wo);
        Assert.True(rows.Count == 1, $"the order has one live loto item for the procedure: {string.Join(" || ", rows)}");
        var p = rows[0].Split('|')[1];
        return p.Length == 0 ? null : Guid.Parse(p);
    }

    public static Task<long> AcksAsync(TestDatabase fx, Guid org, Guid wo) => fx.CountAsync(org, "SELECT count(*) FROM app.work_order_safety_ack WHERE work_order_id = @w", ("w", wo));

    public static Task<string> LastSnapshotAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce((SELECT snapshot::text FROM app.work_order_safety_ack WHERE work_order_id = @w ORDER BY recorded_at DESC, id DESC LIMIT 1), '')", ("w", wo)));

    /// <summary>The order at in_progress: approved by administrator A, acknowledged and started by <paramref name="tech"/> at <see cref="R9Clk.Now"/>.</summary>
    public static async Task StartedAsync(Lib l, Guid wo, R2Pack.Person tech)
    {
        await R9Calc.OkAsync(await MoveAsync(l.X.AdminA, wo, "approve"), "approve the order");
        await R9Calc.OkAsync(await AckAsync(tech.Client, wo), "acknowledge the safety panel");
        await R9Calc.OkAsync(await MoveAsync(tech.Client, wo, "start"), "start the order");
    }

    // ------------------------------------------------------------------------------------------- qualifications (P6, P8)

    private static JsonElement Shipped() =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(R12Pack.ShippedFolder, R12Rec.ShippedPack + ".pack.json"))).RootElement.GetProperty("content").Clone();

    /// <summary>The name of the qualification type the shipped document-subject requirement names (provisioned at switch-on, F573).</summary>
    public static string TypeName() =>
        Shipped().GetProperty("qualification_requirements").EnumerateArray().First(q => q.GetProperty("subject_kind").GetString() == "document")
            .GetProperty("qualification_type").GetProperty("name").GetString()!;

    public static async Task<Guid> TypeIdAsync(TestDatabase fx, Guid org)
    {
        var name = TypeName();
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.qualification_type WHERE name = @n", ("n", name)));
        Assert.True(ids.Count == 1, $"the shipped qualification type \"{name}\" exists in the organization after switch-on (F573): {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>A qualification scoped to the procedure (document, revision, role) issued on <paramref name="issued"/> by administrator A; its id.</summary>
    public static async Task<Guid> ScopedAsync(TestDatabase fx, Lib l, Guid user, Guid doc, int revision, string role, string issued = "2027-03-02", ApiClient? by = null,
        Guid? trainer = null, Dictionary<string, object?>? basis = null) =>
        await R4P.AddQualOkAsync(by ?? l.X.AdminA, user, R4P.QualBody(await TypeIdAsync(fx, l.X.Org), issued, null, "document", doc, revision, role, basis, null, trainer),
            $"scoped qualification {role} on revision {revision}");

    public static Task<JsonObject[]> TasksApiAsync(ApiClient c, Guid doc) => R9Calc.ListAsync(c, $"{Retraining}?documentId={doc}");

    public static Task<HttpResponseMessage> CompleteTaskAsync(ApiClient c, Guid task, Guid? trainer, string trainedOn, int? revision = null, string? trainerName = null) =>
        R9Calc.OpPostAsync(c, $"{Retraining}/{task}/complete", new Dictionary<string, object?>
        {
            ["trainerUserId"] = trainer, ["trainerName"] = trainerName, ["trainedOn"] = trainedOn, ["revisionNo"] = revision,
        });

    public static Task<HttpResponseMessage> ManualTasksAsync(ApiClient c, Guid doc, Guid[] users, string trigger, string? reason) =>
        R9Calc.OpPostAsync(c, Retraining, new Dictionary<string, object?> { ["userIds"] = users, ["documentId"] = doc, ["triggerKind"] = trigger, ["reason"] = reason });

    // ------------------------------------------------------------------------------------------- point of work (P7)

    public static Task<HttpResponseMessage> PrintAsync(ApiClient c, Guid doc, int n, Guid? wo = null) =>
        c.GetAsync($"{Documents}/{doc}/revisions/{n}/print" + (wo is { } w ? $"?workOrderId={w}" : string.Empty));

    public static Task<HttpResponseMessage> ExportAsync(ApiClient c, Guid doc, int n) => c.GetAsync($"{Documents}/{doc}/revisions/{n}/export");

    public static async Task<JsonObject[]> ScanProceduresAsync(ApiClient c, Guid asset)
    {
        var res = await R5.ScanAsync(c, await R5.ShortCodeAsync(c, asset));
        var body = await R9Calc.OkAsync(res, "scan the asset label");
        Assert.True(body["procedures"] is JsonArray, $"the scan result carries procedures[] (SAF-22 design): {body.ToJsonString()}");
        return [.. body["procedures"]!.AsArray().OfType<JsonObject>()];
    }

    // ------------------------------------------------------------------------------------------- misc

    public static string Day(DateTimeOffset at) => SiteDay(at).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly SiteDay(DateTimeOffset at) => Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(at, Chicago);

    public static async Task<string> BodyAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    public static bool Ok(HttpResponseMessage r) => r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created;
}
