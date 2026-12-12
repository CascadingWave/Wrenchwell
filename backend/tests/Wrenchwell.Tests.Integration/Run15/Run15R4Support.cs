using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 round R4 QA helpers (Pack D training, policy acknowledgment, guards and reports: REC-47 to REC-53, REC-57), written red first: routes are
/// JSON over HTTP, the new table SQL text, the new services found by name (the project compiles before the round exists). Synthetic data only.
/// Reuses R15 (R1), R15b (R2), R15c (R3 world E1: aging 365, regulated_records on, Dana and Rosalie attested, 08:00 of 2027-01-18), R3Sig,
/// R2Pack, R5 (controlled documents), R12Pack/R12Rec (fixture packs, links, the refusal row reader) and R9Clk (ONE mutable clock). The Developer's
/// G3.2/G3.3 rulings govern the R4 spec where they differ (SA19, SA20, SA22, F1601, F1605, F1607, F1614, F1615, F1619, F1620). QA contracts (each
/// lives here once; the Developer honours them or raises them at Gate 4):
/// D1. Policy (F1614): a policy is a controlled document (POST /controlled-documents) whose "Controlled document type" value is esign_policy (a value
///     the regulated_records content ships through extends_list_name; QA never adds it). The setting regulated_records.policy_ack_document_kinds
///     matches that type code, never document_kind_code. A revision added with an effectiveDate later than today is "upcoming" until that date.
/// D2. Acknowledge: POST /api/v1/regulated-records/policy-acknowledgments {documentId, revisionNo, fileSha256, confirm} (X-Client-Operation-Id)
///     answers 201 {id, documentId, revisionNo, acknowledgedAt}; fileSha256 is the hex of app.file_object.sha256 of the revision (compared
///     case-insensitively). Refusals: 409 already_acknowledged {id, acknowledgedAt of the first row}; 409 policy_ack_revision_not_current
///     {currentRevisionNo}; 422 policy_ack_file_changed; 422 for confirm false; 403 policy_ack_shared_device; 403 regulated_action_person_only
///     for a non-person (one identity.policyack.refused row in its own unit); the unknown-id 404 (same body as a random id) for another
///     organization's document. GET .../policy-acknowledgments/pending answers {items:[{documentId, title, revisionNo, effectiveOn, blocking,
///     state in_force|upcoming}]}; GET .../policy-acknowledgments?userId=&amp;documentId= answers {items:[{id, userId, documentId, revisionNo,
///     acknowledgedAt, fileSha256, sessionId}]} (audit.view, organization level; others their own rows only).
/// D3. Gate: a part11 signature (slot route POST /pack-records/{id}/signatures) of a person without an acknowledgment of the revision in force is
///     409 policy_ack_required with extension documents[{documentId, title, revisionNo}] and one records.signature.refused row naming the code;
///     a simple-level signature is never gated; no policy in force means no gate. regulated_records.policy_ack_block false (A drafts, B approves
///     on the F1605 routes) opens the gate.
/// D4. Grant warning (REC-47): POST /users/{id}/role-assignments answers 2xx {id, warnings:[{code ers_training_missing|ers_training_expired|
///     ers_training_suspended|ers_training_revoked, typeName, expiresOn?}]} (warnings empty or absent for a covered person or a role without a
///     sign verb) and writes identity.qualification.warning_at_grant (entity app_user = the person). The qualification type "Electronic records and
///     signature training" is provisioned at switch-on from the shipped qualification_requirements (found by name).
/// D5. External signers (REC-52, PD14): with the pack on and the level part11, a sign-only account is refused 403 external_signer_part11_refused at
///     signing (records.signature.refused), 422 with the same code at slot assignment (POST /pack-records/{id}/slot-assignments) and at account
///     creation (POST /sign-only-accounts); regulated_records.allow_external_signers_part11 true (A drafts, B approves) lets it sign.
/// D6. Signed addendum (REC-50, RC11): a layout key addendum_signature {required, meaning}; POST /pack-records/{id}/addenda then also takes
///     password and secondFactorCode: without them 422 addendum_signature_required and nothing stored; with them one addendum and one
///     app.record_signature row with subject_kind pack_record_addendum and pack_record_addendum_id = the addendum, records.packaddendum.signed;
///     the answer carries {id (the addendum), signatureId}. A replay with the same X-Client-Operation-Id stores nothing more.
/// D7. Refusal rows (REC-50, RC8): a person's edit of a locked record writes ONE records.regulatedaction.refused row (new_value action edit, code
///     record_locked, actor_kind user, record_type); a non-person's PackRecordSignatureLevelService.SaveAsync/ApproveAsync writes ONE row with
///     subject_kind record_type_level (code pack_record_actor_not_allowed kept).
/// D8. Reports (REC-57): GET /reports/{code}/rows?asOf=&amp;from=&amp;to= (the existing envelope, items) and /reports/{code}/export.csv; the seven codes
///     regulated_records.awaiting_signature, .signers, .failed_signings, .credential_events, .access_reviews, .verification_runs, .inspection_copies
///     (plus R3's .signatures_by_signer); row keys are the spec 4.8 column names (snake or camel); a caller without the source permission gets 403.
/// D9. Outside scan (REC-52, RC4): a register document linked with linkKind document, role outside_signature_scan, after the lock (the layout's
///     post_lock_link_kinds); the record view and GET /pack-records/{id}/print carry the label (layout outside_signature_label, else the default
///     text <see cref="OutsideLabel"/>); the signature count is unchanged.
/// </summary>
public static class R15d
{
    public const string V1 = "/api/v1";
    public const string Acks = V1 + "/regulated-records/policy-acknowledgments";
    public const string Pending = Acks + "/pending";
    public const string Reports = V1 + "/reports";

    // codes
    public const string AckRequired = "policy_ack_required";
    public const string AlreadyAcked = "already_acknowledged";
    public const string NotCurrent = "policy_ack_revision_not_current";
    public const string FileChanged = "policy_ack_file_changed";
    public const string SharedDevice = "policy_ack_shared_device";
    public const string ExternalRefused = "external_signer_part11_refused";
    public const string AddendumSigRequired = "addendum_signature_required";
    public const string TrainingMissing = "ers_training_missing";
    public const string TrainingExpired = "ers_training_expired";
    public const string ActorNotAllowed = "pack_record_actor_not_allowed";

    // events
    public const string Acknowledged = "identity.policyack.acknowledged";
    public const string AckRefused = "identity.policyack.refused";
    public const string WarningAtGrant = "identity.qualification.warning_at_grant";
    public const string AddendumSigned = "records.packaddendum.signed";
    public const string SettingDrafted = "config.packsetting.drafted";
    public const string SettingApproved = "config.packsetting.approved";

    // settings and content
    public const string KeyAckBlock = "regulated_records.policy_ack_block";
    public const string KeyAckKinds = "regulated_records.policy_ack_document_kinds";
    public const string KeyStatement = "regulated_records.signing_statement_text";
    public const string KeyAllowExternal = "regulated_records.allow_external_signers_part11";
    public const string KeyClassification = "regulated_records.esystem_classification";
    public const string KeyClassificationNote = "regulated_records.esystem_classification_note";
    public const string PolicyType = "esign_policy";
    public const string TrainingType = "Electronic records and signature training";
    public const string ImportReview = "import_review";
    public const string ImportReviewLabel = "Review of imported record";
    public const string OutsideRole = "outside_signature_scan";
    public const string OutsideLabel = "Attached scan of a signature made outside this system. Not an electronic signature under this pack.";

    // reports (D8)
    public const string RepAwaiting = "regulated_records.awaiting_signature";
    public const string RepSigners = "regulated_records.signers";
    public const string RepFailed = "regulated_records.failed_signings";
    public const string RepCredential = "regulated_records.credential_events";
    public const string RepReviews = "regulated_records.access_reviews";
    public const string RepRuns = "regulated_records.verification_runs";
    public const string RepCopies = "regulated_records.inspection_copies";

    public static readonly string[] R4Reports = [RepAwaiting, RepSigners, RepFailed, RepCredential, RepReviews, RepRuns, RepCopies];

    public static string Day(int month, int day) => new DateOnly(2027, month, day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------------- policy documents (D1)

    /// <summary>The id of the shipped "Controlled document type" value esign_policy (F1614; never added by QA: absent = red).</summary>
    public static async Task<Guid> PolicyTypeValueAsync(TestDatabase fx, Guid org)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT v.id::text FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id
            WHERE l.name_normalized = 'controlled document type' AND v.code = @c AND v.active
            """, ("c", PolicyType)));
        Assert.True(rows.Count == 1, $"the regulated_records content ships the Controlled document type value {PolicyType} (F1614, spec 3.2): {rows.Count}");
        return Guid.Parse(rows[0]);
    }

    /// <summary>The policy "E-Signature Accountability Policy" registered by administrator A as a controlled document (revision 1 in force today); its document id.</summary>
    public static async Task<Guid> PolicyAsync(TestDatabase fx, R9Calc.Ctx x, string title = "E-Signature Accountability Policy")
    {
        var type = await PolicyTypeValueAsync(fx, x.Org);
        var created = await R9Calc.OkAsync(await R5.RegisterAsync(x.AdminA, R5.RegisterForm(title + " " + Hex(4), type, null, x.AdminAId, 12, "2028-01-31")), "register the policy");
        return R9Calc.G(created, "documentId") ?? R9Calc.Id(created);
    }

    /// <summary>A further revision of the policy (effective <paramref name="effectiveOn"/>, null = today).</summary>
    public static Task ReviseAsync(TestDatabase fx, R9Calc.Ctx x, Guid doc, string? effectiveOn = null) =>
        R5.ReviseOkAsync(fx, x, x.AdminA, doc, "policy text revision " + Hex(6), effectiveOn);

    /// <summary>The stored file hash (hex, lower case) of revision <paramref name="rev"/> of the document.</summary>
    public static async Task<string> FileHashAsync(TestDatabase fx, Guid org, Guid doc, int rev)
    {
        var sha = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT f.sha256 FROM app.document_revision r JOIN app.file_object f ON f.id = r.file_object_id WHERE r.document_id = @d AND r.revision_no = @n
            """, ("d", doc), ("n", rev)));
        return sha.ToLowerInvariant();
    }

    public static Task<HttpResponseMessage> AckAsync(ApiClient c, Guid doc, int rev, string? sha, bool confirm = true, string? op = null) =>
        R9Calc.OpPostAsync(c, Acks, new Dictionary<string, object?> { ["documentId"] = doc, ["revisionNo"] = rev, ["fileSha256"] = sha, ["confirm"] = confirm }, op);

    public static async Task<JsonObject> AckOkAsync(TestDatabase fx, R9Calc.Ctx x, R2Pack.Person p, Guid doc, int rev) =>
        await R9Calc.OkAsync(await AckAsync(p.Client, doc, rev, await FileHashAsync(fx, x.Org, doc, rev)), $"{p.Name} acknowledges revision {rev}");

    /// <summary>"revision_no|file_sha256|acknowledged_at|session_id" rows of the person's acknowledgments of the document.</summary>
    public static Task<List<string>> AckRowsAsync(TestDatabase fx, Guid org, Guid user, Guid doc) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT revision_no::text, lower(file_sha256), to_char(acknowledged_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"'), coalesce(session_id::text, '')
            FROM app.policy_acknowledgment WHERE user_id = @u AND document_id = @d ORDER BY revision_no
            """, ("u", user), ("d", doc)));

    /// <summary>An acknowledgment row inserted by the harness (owner context, triggers on; created_by = the person, the self rule) for the isolation tests; its id.
    /// Run 16 R4 (FX16-27, M291, disclosed amendment F1858): the row carries the person's own latest personal session (a null session is refused now).</summary>
    public static async Task<Guid> InsertAckAsync(TestDatabase fx, Guid org, Guid user, Guid doc, int rev = 1)
    {
        var id = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO app.policy_acknowledgment (org_id, id, user_id, document_id, revision_id, revision_no, document_kind_code, document_title, file_sha256,
                                                   signer_name_printed, session_id, acknowledged_at, created_by, updated_by)
            SELECT @o, @i, @u, d.id, r.id, r.revision_no, 'esign_policy', d.title, f.sha256, u.full_name,
                   (SELECT s.id FROM app.session s WHERE s.org_id = @o AND s.user_id = @u AND s.kind <> 'shared_device' AND NOT s.shared_device_declared
                    ORDER BY s.created_at DESC LIMIT 1), now(), @u, @u
            FROM app.document d JOIN app.document_revision r ON r.document_id = d.id AND r.revision_no = @n JOIN app.file_object f ON f.id = r.file_object_id
            JOIN app.app_user u ON u.id = @u
            WHERE d.id = @d
            """, ("o", org), ("i", id), ("u", user), ("d", doc), ("n", rev));
        return id;
    }

    // ------------------------------------------------------------------------------------------- signing (D3, D5)

    /// <summary>A test_pack_slotted_action record at South created by <paramref name="by"/>, the type set to Part 11 first (a raise, in force at once).</summary>
    public static async Task<Guid> Part11RecordAsync(R9Calc.Ctx x, ApiClient by, string title)
    {
        await Part11Async(x, Slotted);
        return await SlottedAsync(by, x, title + "-" + Hex(4).ToUpperInvariant());
    }

    /// <summary>The records.signature.refused rows about the record whose payload or reason names <paramref name="code"/>.</summary>
    public static async Task<long> RefusedWithAsync(TestDatabase fx, Guid org, Guid record, string code) =>
        (await AuditTextAboutAsync(fx, org, Refused, record)).Split(" | ").LongCount(t => t.Contains(code, StringComparison.Ordinal));

    public static Task<HttpResponseMessage> AssignRawAsync(ApiClient c, Guid record, int slot, Guid user) =>
        R9Calc.OpPostAsync(c, $"{PackRecords}/{record}/slot-assignments", new { slotNo = slot, userId = user });

    // ------------------------------------------------------------------------------------------- reports (D8)

    public static string RowsPath(string code, string? query = null) => $"{Reports}/{code}/rows?asOf=2027-01-18&from=2027-01-01&to=2027-01-31{query}";

    public static Task<JsonObject[]> RowsAsync(ApiClient c, string code, string? query = null) => R15c.GetRowsAsync(c, RowsPath(code, query));

    public static JsonObject? RowOf(JsonObject[] rows, string key, Guid id) => rows.FirstOrDefault(r => string.Equals(R15c.Str(r, key), id.ToString(), StringComparison.OrdinalIgnoreCase));

    public static bool? Flag(JsonObject row, string key) => R7.P(row, key) is JsonValue v ? (v.TryGetValue<bool>(out var b) ? b : bool.TryParse(v.ToString(), out var p) ? p : null) : null;

    // ------------------------------------------------------------------------------------------- audit marks

    public static Task<long> SeqAsync(TestDatabase fx, Guid org) => R12Rec.SeqAsync(fx, org);

    public static Task<List<string>> SinceAsync(TestDatabase fx, Guid org, long seq) => R12Rec.AuditSinceAsync(fx, org, seq);

    /// <summary>The rows after <paramref name="seq"/> of <paramref name="action"/> ("action|actor_kind|source|entity_type|new_value").</summary>
    public static async Task<List<string>> SinceOfAsync(TestDatabase fx, Guid org, long seq, string action) =>
        [.. (await SinceAsync(fx, org, seq)).Where(r => r.StartsWith(action + "|", StringComparison.Ordinal))];

    // ------------------------------------------------------------------------------------------- the R4 fixture pack (D6, D9)

    /// <summary>
    /// A fresh fixture pack (__PACK__ = a new code) with two regulated record types that lock on signing (one required slot, meaning reviewed):
    /// __PACK___addsig (default level part11; layout addendum_signature {required true, meaning reviewed}, post_lock_link_kinds [document]) and __PACK___plain (the same
    /// without addendum_signature: an unsigned addendum with a reason, as today). Today the loader ignores the unknown layout key, so the file loads.
    /// </summary>
    public const string AddendaFixture = """
        {
          "pack": { "code": "__PACK__", "name": "QA R15 R4 addenda (__PACK__)", "version": "1.0.0", "umbrella": "safety" },
          "content": {
            "version": "1", "citation": "starter structure", "effectiveFrom": "2027-01-01", "releasedOn": "2027-01-01",
            "summary": "QA integration fixture: signed addendum and outside scan label",
            "signature_meanings": [ { "code": "reviewed", "label": "Reviewed" } ],
            "record_types": [
              { "code": "__PACK___addsig", "name": "Calibration visit (QA __PACK__)", "module": "records", "table": "app.pack_record", "event": "closed",
                "purge": false, "regulated": true, "pack_code": "__PACK__", "signature_level": "part11",
                "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ], "retention": "none stated" },
              { "code": "__PACK___plain", "name": "Batch review (QA __PACK__)", "module": "records", "table": "app.pack_record", "event": "closed",
                "purge": false, "regulated": true, "pack_code": "__PACK__", "signature_level": "simple",
                "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ], "retention": "none stated" }
            ],
            "record_layouts": [
              { "record_type_code": "__PACK___addsig", "layout_version": 1, "citation": "none stated",
                "fields": [ { "code": "note", "label": "Note", "kind": "text", "required": true, "max_length": 200 } ],
                "statuses": [ { "code": "open", "label": "Open", "closing": false, "requires_verb": null }, { "code": "closed", "label": "Closed", "closing": true, "requires_verb": null } ],
                "lock_on_signing": true, "post_lock_link_kinds": [ "document" ], "addendum_signature": { "required": true, "meaning": "reviewed" } },
              { "record_type_code": "__PACK___plain", "layout_version": 1, "citation": "none stated",
                "fields": [ { "code": "note", "label": "Note", "kind": "text", "required": true, "max_length": 200 } ],
                "statuses": [ { "code": "open", "label": "Open", "closing": false, "requires_verb": null }, { "code": "closed", "label": "Closed", "closing": true, "requires_verb": null } ],
                "lock_on_signing": true, "post_lock_link_kinds": [ "document" ] }
            ],
            "signature_slot_rules": [
              { "record_type": "__PACK___addsig", "slot_no": 1, "label": "Verified by", "meaning": "reviewed", "signer_role": "verifier", "required": true, "signer_mode": "single", "excluded_sets": [] },
              { "record_type": "__PACK___plain", "slot_no": 1, "label": "Verified by", "meaning": "reviewed", "signer_role": "verifier", "required": true, "signer_mode": "single", "excluded_sets": [] }
            ]
          }
        }
        """;

    public sealed record Addenda(string Pack, Guid PackId)
    {
        public string Signed => Pack + "_addsig";

        public string Plain => Pack + "_plain";
    }

    /// <summary>The addenda fixture loaded under a new code and switched on for the organization (at <see cref="R9Clk.Now"/>).</summary>
    public static async Task<Addenda> AddendaPackAsync(TestDatabase fx, R9Calc.Ctx x)
    {
        var pack = "qa15r4" + Hex(8);
        var dir = R12Pack.NewFolder("r15r4-addenda");
        await File.WriteAllBytesAsync(Path.Combine(dir, pack + ".pack.json"), new UTF8Encoding(false).GetBytes(R12Pack.Fill(AddendaFixture, pack)));
        var report = await R12Pack.Loader().LoadFolderAsync(dir);
        Assert.All(report.Files, f => Assert.True(f.Outcome == PackFileOutcome.Loaded, "the R4 addenda fixture loads: " + R12Pack.Show(f)));
        var id = await R12Pack.PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, id, "on", null, "QA signed addendum programme starts"), "addenda fixture on (organization)");
        return new Addenda(pack, id);
    }

    /// <summary>A record of <paramref name="type"/> at South created by <paramref name="by"/>, then slot 1 signed by <paramref name="signer"/> (locks it).</summary>
    public static async Task<Guid> LockedAsync(TestDatabase fx, R9Calc.Ctx x, R2Pack.Person by, R2Pack.Person signer, string type, string title, F f = F.Both)
    {
        var rec = R9Calc.Id(await R2Pack.CreateOkAsync(by.Client, R2Pack.RecordBody(type, x.South, title + "-" + Hex(4).ToUpperInvariant(), new() { ["note"] = "Gauge 7 checked against the reference (QA)" }), $"create {title}"));
        await SignOkAsync(fx, signer, rec, 1, f, $"{signer.Name} signs slot 1 of {title}");
        Assert.True(await fx.CountAsync(x.Org, "SELECT count(*) FROM app.pack_record WHERE id = @r AND locked_at IS NOT NULL", ("r", rec)) == 1, $"{title} is locked (set-up control)");
        return rec;
    }

    public static Dictionary<string, object?> AddendumBody(string reason, string? password = null, string? code = null) => new()
    {
        ["fieldCode"] = "note", ["newValue"] = "Gauge 7 re-read: 0.02 bar offset noted (QA)", ["reason"] = reason, ["password"] = password, ["secondFactorCode"] = code,
        ["credential"] = password, ["secondFactor"] = code,
    };

    public static Task<HttpResponseMessage> AddendumAsync(ApiClient c, Guid rec, Dictionary<string, object?> body, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{PackRecords}/{rec}/addenda", body, op);

    public static Task<long> AddendaAsync(TestDatabase fx, Guid org, Guid rec) => fx.CountAsync(org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r", ("r", rec));

    /// <summary>The record_signature rows naming an addendum of the record (subject kind pack_record_addendum, M291 column).</summary>
    public static Task<long> AddendumSigsAsync(TestDatabase fx, Guid org, Guid rec) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.record_signature s WHERE s.subject_kind = 'pack_record_addendum'
            AND (to_jsonb(s)->>'pack_record_addendum_id')::uuid IN (SELECT a.id FROM app.pack_record_addendum a WHERE a.pack_record_id = @r)
            """, ("r", rec));

    /// <summary>"slot|record_hash" of the record's own slot signatures (subject pack_record), to prove they never move.</summary>
    public static Task<List<string>> OwnSigsAsync(TestDatabase fx, Guid org, Guid rec) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(slot_no::text, ''), encode(record_hash, 'hex') FROM app.record_signature WHERE pack_record_id = @r AND subject_kind = 'pack_record' ORDER BY slot_no
            """, ("r", rec)));

    // ------------------------------------------------------------------------------------------- services driven as another actor kind

    /// <summary>
    /// <paramref name="typeName"/>.<paramref name="method"/> (most parameters) run in a unit of work of <paramref name="org"/> as
    /// <paramref name="kind"/> with <paramref name="source"/>: Guid parameters take <paramref name="guids"/> in order, string parameters
    /// <paramref name="strings"/>, int <paramref name="number"/>, bool <paramref name="flag"/>, a CancellationToken None, any other parameter is built
    /// from <paramref name="request"/> (camelCase). The exception thrown (unwrapped), or null. A missing type or method fails the test (red).
    /// </summary>
    public static async Task<Exception?> ActAsync(Guid org, ActorKind kind, Guid actorId, string source, string typeName, string method, object? request = null,
        Guid[]? guids = null, string[]? strings = null, int number = 1, bool flag = true)
    {
        foreach (var asm in new[] { "Wrenchwell.Modules.Retention", "Wrenchwell.Modules.Identity", "Wrenchwell.Modules.Work", "Wrenchwell.Modules.Assets" })
        {
            try
            {
                Assembly.Load(asm);
            }
            catch (FileNotFoundException)
            {
            }
        }

        var type = TypeNamed(typeName);
        Assert.True(type is not null, $"the service {typeName} exists (R4 spec 4)");
        var m = type!.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(x => x.Name == method).OrderByDescending(x => x.GetParameters().Length).FirstOrDefault();
        Assert.True(m is not null, $"{typeName}.{method} exists (R4 spec 4)");
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var json = JsonSerializer.Serialize(request ?? new { }, web);
        var ex = await Record.ExceptionAsync(() => JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorKind = kind;
            actor.ActorId = actorId;
            actor.ActorName = "QA " + kind;
            actor.Source = source;
            var svc = sp.GetService(type) ?? ActivatorUtilities.CreateInstance(sp, type);
            int g = 0, s = 0;
            var args = m!.GetParameters().Select(p => p.ParameterType == typeof(Guid) ? (guids is { } a && g < a.Length ? a[g++] : Guid.Empty)
                : p.ParameterType == typeof(string) ? (strings is { } t && s < t.Length ? t[s++] : null)
                : p.ParameterType == typeof(int) ? number
                : p.ParameterType == typeof(bool) ? flag
                : p.ParameterType == typeof(CancellationToken) ? CancellationToken.None
                : p.ParameterType == typeof(IPAddress) ? null
                : JsonSerializer.Deserialize(json, p.ParameterType, web)).ToArray();
            await (Task)m.Invoke(svc, args)!;
            return 0;
        }));
        return ex is TargetInvocationException ti ? ti.InnerException : ex;
    }

    public static string Show(Exception? ex) => R12Rec.Show(ex);

    public static bool Is(Exception? ex, int status, string code) => ex is CodedException c && c.Status == status && c.Code == code;

    /// <summary>The unknown-id 404 body (traceId removed) of a GET of a random document id.</summary>
    public static async Task<string> UnknownDocAsync(ApiClient c) => await Inv.NotFoundBodyAsync(await c.GetAsync($"{R5.Documents}/{Guid.CreateVersion7()}"), "random document");
}
