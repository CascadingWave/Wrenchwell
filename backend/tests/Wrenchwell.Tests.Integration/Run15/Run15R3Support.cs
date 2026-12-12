using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 round R3 QA helpers (Pack D credentials, copies, retention and validation: REC-31 to REC-41, REC-43 to REC-46), written red first:
/// routes are JSON over HTTP, the new tables SQL text, the new jobs found by name (the project compiles before the round exists). Synthetic data
/// only. Reuses R15 (R1), R15b (R2), R3Sig, R2Pack, R5, R7 and R9Clk (ONE mutable clock; the entries' dates run on 2027-01-18, R3Sig.Day16,
/// unless a scenario needs a later day). The Developer's G3.2/G3.3 rulings govern the R3 spec where they differ (SA14 to SA18, SA21, F1601 to
/// F1608, F1620, F1623, F1624): table credential_reset_request is R2's M266/M267 with R3's names; the integrity service is
/// SignatureIntegrityService.VerifyAllAsync (R1, POST /audit/verify-signatures); restore.sh AND restore.ps1 gain the signature step.
/// QA contracts (each lives here once; the Developer honours them or raises them at Gate 4):
/// E1. World (all R3 tests): R3Sig.OrgAsync (test_pack on, site South "North Plant" of the entries), tenant password_aging_days set to 365 BEFORE
///     regulated_records is switched on (the pack's shipped default of 90 is then not written, PD12/SA18, and the 2027 clock never ages the
///     fixture passwords, which were set on the real date), then regulated_records on (notice v1) and the signers attested (REC-25 backstop).
/// E2. Rule and policy values: signature.failure_disable_count is an organization value of rule set workorders.signature (R5.RuleNumberAsync,
///     with failure_throttle_count and failures_notice_count raised to 10 so the 3-attempt throttle and the 5-failure notice stay out of the way
///     unless a test sets them). The credential knobs cannot be organization rule values: platform.security_defaults is PlatformOnly and its
///     organization versions are IGNORED by RuleLookup (RuleLookup.cs:179-194). QA reads them as protected regulated_records pack settings on
///     the F1605 routes (PUT /regulated-records/settings/{key}, A drafts, B approves, the drafter approving is refused):
///     regulated_records.credential_review_periodic (bool), regulated_records.credential_check_interval_days,
///     regulated_records.credential_check_grace_days, regulated_records.access_review_interval_days (numbers). One helper (PolicyAsync) carries
///     the choice; if the Developer rules another seam, only PolicyAsync changes.
/// E3. Credential requests (R3 kinds): POST /credential-requests {targetUserId, kind, reason, targetFactorId?}; kinds factor_deauthorize (needs
///     targetFactorId of the target's own factor; another person's factor 422), recovery_codes_void and signing_unlock (the target's open
///     signing_lock is cleared: cleared_at, cleared_by, cleared_by_request_id; identity.signinglock.cleared). Today these kinds answer 422
///     credential_request_kind_not_available. Every applied request writes identity.credential.recalled (password_recall) or the kind's
///     effect row and notifies the target with credential.recalled.
/// E4. Signing lock (REC-33): app.signing_lock (user_id, locked_at, failures, window_minutes, record_type, record_id, site_id, cleared_at,
///     cleared_by, cleared_by_request_id). An open lock refuses every signature of the person with 403 signature_disabled_pending_reset (a
///     records.signature.refused or workorders.signature.refused row in its own unit; never counted as a failure). GET /signing-locks (users.administer)
///     {items:[{id, userId, lockedAt, failures, recordType, recordId, clearedAt, clearedByRequestId}]}; GET /signing-locks/{id} (QA route, the
///     unknown-id 404 across organizations); GET /account/signing-status {disabled, since}. Notice signature.disabled (emergency) to the
///     administrators and the security contact, its text keys name, count, record, at.
/// E5. Credential check (REC-34): app.credential_check (user_id, kind, due_on, requested_at, checked_at, result, reason_code, factor_id); Worker job
///     CredentialCheckJobs (static RunInScopeAsync, the R9Clk.JobAsync shape) inserts and lapses; GET /account/credential-check answers the
///     person's open check {id, dueOn, result} (or {id: null} when none); POST /account/credential-check {checkId?, code}; a checkId of another
///     organization or person answers the unknown-id 404; GET /credential-checks?result= (users.administer) {items:[{id, userId, result,
///     reasonCode, dueOn}]}; GET /credential-checks/{id} (QA route, unknown-id 404 across organizations). Notices credential.check_due,
///     credential.check_lapsed.
/// E6. Access review (REC-35): GET /access-reviews/due {dueOn, state not_set|upcoming|due|overdue, lastClosedAt}; POST /access-reviews (operation
///     id) answers 2xx {id} = the pack record id of record type access_review (a replay and a second administrator get the same id); its entries
///     (app.pack_record_entry) kinds reviewed_person, deactivated_person, flagged_event carry the user id in fields.user_id; fields holders_count,
///     changes_made; slot 1 meaning review signed through POST /pack-records/{id}/signatures. Worker job AccessReviewDueJobs (R9Clk.JobAsync shape)
///     sends access_review.due once per cycle. First cycle due = the approved setting's effective date plus the interval.
/// E7. Inspection set (REC-36, REC-37): POST /exports {kind record_packet, entityType inspection_set, entityId null, formats [readable, electronic],
///     from, to, filter {recordTypeCodes[], from, to, signerUserId?, meaning?, status?, siteId?}} with X-Client-Operation-Id answers 202 {id}; the
///     queue is run by R7.RunQueueAsync; the ZIP (GET /exports/{id}/file) holds manifest.json (counts {records_included, records_excluded,
///     signatures_included}, partial, excluded_reasons[] codes only), verify.json (array, or {signatures: [...]}, rows {signature_id,
///     signer_user_id, signer_name_printed, meaning, signed_at, level, hash_alg, record_version, stored_hash_ok, live_result}), signatures.csv
///     (header row with the same column names) and a readable index.html. The single-record export (kind single_record, entityType pack_record)
///     gains verify.json and signatures.csv (both listed in manifest.files) and manifest schema_version "1.1".
/// E8. Packet verify (REC-37): POST /packets/{id}/verify (records.export, spec route) answers {passed, filesChecked, mismatches[]} like the export
///     verify (Records/ExportTests PLT24_AC5); a failed one names the entry; 410 packet_expired past the packet retention; another organization's
///     id the unknown-id 404 with no reporting.packet.hashes_verified row.
/// E9. Audit filter (REC-39): GET /audit/events?relatedToRecordId= (disk route; the spec's "/audit" is /audit/events, RecordsEndpoints.cs:21)
///     {items:[{action, entityId, ...}]} (or a bare array).
/// E10. Signed-record search (REC-40): GET /reports/regulated_records.signatures_by_signer/rows?from=&amp;to=&amp;signerUserId=&amp;signerName=&amp;status=
///     rows (rows or items) carry signature_id, record_id, signer_name_printed, signer_user_id, meaning, signed_at, status valid|content_changed.
/// E11. Documents (REC-46): the register document types validation_package and user_guide come from the pack's "Controlled document type" values;
///     GET /documents/{id} and the revision file route refuse a restricted type to a caller without an Administrator or Read-only/Auditor role
///     (the unknown-id 404); every register document download writes assets.documentrevision.downloaded before the bytes.
/// </summary>
public static class R15c
{
    private const string V1 = "/api/v1";
    public const string Api = V1;
    public const string SigningLocks = V1 + "/signing-locks";
    public const string SigningStatus = V1 + "/account/signing-status";
    public const string MyCheck = V1 + "/account/credential-check";
    public const string Checks = V1 + "/credential-checks";
    public const string ReviewsDue = V1 + "/access-reviews/due";
    public const string Reviews = V1 + "/access-reviews";
    public const string AuditEvents = V1 + "/audit/events";
    public const string Packets = V1 + "/packets";
    public const string SignaturesReport = "regulated_records.signatures_by_signer";

    // codes
    public const string Disabled = "signature_disabled_pending_reset";
    public const string Throttled = "signature_throttled";
    public const string KindNotAvailable = "credential_request_kind_not_available";
    public const string SeparateApprover = "separate_approver_required";
    public const string PersonOnly = "regulated_action_person_only";
    public const string CheckThrottled = "credential_check_throttled";

    // kinds
    public const string FactorDeauthorize = "factor_deauthorize";
    public const string CodesVoid = "recovery_codes_void";
    public const string SigningUnlock = "signing_unlock";

    // events
    public const string LockSet = "identity.signinglock.set";
    public const string LockCleared = "identity.signinglock.cleared";
    public const string Recalled = "identity.credential.recalled";
    public const string Deauthorized = "identity.credential.deauthorized";
    public const string CheckPassed = "identity.credentialcheck.passed";
    public const string CheckAttemptFailed = "identity.credentialcheck.attempt_failed";
    public const string ReviewStarted = "records.accessreview.started";
    public const string CopyBuilt = "records.inspectioncopy.built";
    public const string CopyRefused = "records.inspectioncopy.refused";
    public const string PacketCreated = "reporting.packet.created";
    public const string PacketVerified = "reporting.packet.hashes_verified";
    public const string Downloaded = "assets.documentrevision.downloaded";

    // notices
    public const string NoticeDisabled = "signature.disabled";
    public const string NoticeRecalled = "credential.recalled";
    public const string NoticeCheckDue = "credential.check_due";
    public const string NoticeCheckLapsed = "credential.check_lapsed";
    public const string NoticeReviewDue = "access_review.due";

    // policy keys (E2)
    public const string KeyPeriodic = "regulated_records.credential_review_periodic";
    public const string KeyCheckInterval = "regulated_records.credential_check_interval_days";
    public const string KeyCheckGrace = "regulated_records.credential_check_grace_days";
    public const string KeyReviewInterval = "regulated_records.access_review_interval_days";
    public const string KeyDisableCount = "signature.failure_disable_count";

    public const string WrongPassword = "Not-The-Password-2027";

    // ------------------------------------------------------------------------------------------- worlds (E1)

    public sealed record W(R9Calc.Ctx X, R2Pack.Person Dana, R2Pack.Person Rosalie);

    public static Task SetAgingAsync(TestDatabase fx, Guid org, int? days) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, "UPDATE app.tenant_configuration SET password_aging_days = @d, row_version = row_version + 1", ("d", days)), commit: true);

    /// <summary>E1: a fresh organization with Dana and Rosalie (pack_records verbs at South) signed in, aging 365, regulated_records on, both attested; clock 08:00 of 2027-01-18.</summary>
    public static async Task<W> WorldAsync(TestDatabase fx, string key, bool rrOn = true)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(7);
        var dana = await SignerAsync(fx, x, "Dana");
        var rosalie = await SignerAsync(fx, x, "Rosalie");
        await SetAgingAsync(fx, x.Org, 365);
        if (rrOn)
        {
            await R15.RrOnAsync(fx, x);
            await R15b.AttestAsync(x.AdminB, dana.Id);
            await R15b.AttestAsync(x.AdminB, rosalie.Id);
        }

        Now = Day16(8);
        return new W(x, dana, rosalie);
    }

    // ------------------------------------------------------------------------------------------- rule values and policy (E2)

    /// <summary>signature.failure_disable_count (0 = off) with the throttle and the administrator notice moved out of the way (10).</summary>
    public static async Task DisableCountAsync(TestDatabase fx, R9Calc.Ctx x, int count, int throttleCount = 10, int noticeCount = 10)
    {
        await R5.RuleNumberAsync(fx, x, "workorders.signature", KeyDisableCount, count, "failed attempts");
        await R5.RuleNumberAsync(fx, x, "workorders.signature", "signature.failure_throttle_count", throttleCount, "failed attempts");
        await R5.RuleNumberAsync(fx, x, "workorders.signature", "signature.failures_notice_count", noticeCount, "failed attempts");
    }

    /// <summary>E2: a credential policy value drafted by A (effective <paramref name="from"/>) and approved by B; the draft id.</summary>
    public static async Task<Guid> PolicyAsync(R9Calc.Ctx x, string key, object value, string from = "2027-01-18") =>
        await R15b.SettingAsync(x, key, null, value, from);

    // ------------------------------------------------------------------------------------------- signing failures (E4)

    /// <summary>One wrong-password signing attempt of slot 1 of a test_pack_vehicle_hold record (simple level, password only); the answer.</summary>
    public static async Task<HttpResponseMessage> WrongAsync(TestDatabase fx, R2Pack.Person p, Guid record, ApiClient? client = null)
    {
        var c = client ?? p.Client;
        return await PostSigAsync(c, record, SigBody(1, await VersionAsync(c, record), WrongPassword, null));
    }

    public static async Task<Guid> HoldAsync(ApiClient c, R9Calc.Ctx x, string title, Guid? site = null) =>
        R9Calc.Id(await R2Pack.CreateOkAsync(c, R2Pack.RecordBody(Hold, site ?? x.South, title, new() { ["template"] = "standard", ["defect"] = "Brake lamp out" }), $"create {title}"));

    /// <summary>
    /// Harness (owner, triggers off): the record moved on after signing (field defect changed, record_version + 1). Disk finding: the F1604
    /// freeze refuses a route edit of a signed Run 9 type (409 record_partially_signed), so "edited after signing" is reachable only this way.
    /// </summary>
    public static Task MovedOnAsync(TestDatabase fx, Guid record) =>
        fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.pack_record SET fields = jsonb_set(fields, '{defect}', '"Brake lamp replaced"'), record_version = record_version + 1, row_version = row_version + 1 WHERE id = @r
            """, ("r", record));

    public static Task<long> OpenLocksAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.signing_lock WHERE user_id = @u AND cleared_at IS NULL", ("u", user));

    public static Task<Guid> OpenLockIdAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.signing_lock WHERE user_id = @u AND cleared_at IS NULL", ("u", user)));

    /// <summary>A lock row inserted by the harness (owner context, triggers on) for the isolation tests; its id.</summary>
    public static async Task<Guid> InsertLockAsync(TestDatabase fx, Guid org, Guid user, int failures = 5)
    {
        var id = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO app.signing_lock (org_id, id, user_id, locked_at, failures, window_minutes, record_type, created_by, updated_by)
            VALUES (@o, @i, @u, now(), @f, 10, 'test_pack_vehicle_hold', @u, @u)
            """, ("o", org), ("i", id), ("u", user), ("f", (short)failures));
        return id;
    }

    // ------------------------------------------------------------------------------------------- credential checks (E5)

    public static Task CheckJobAsync(Guid org, DateTimeOffset at, int times = 1) => JobAsync("CredentialCheckJobs", org, at, times);

    public static Task ReviewJobAsync(Guid org, DateTimeOffset at, int times = 1) => JobAsync("AccessReviewDueJobs", org, at, times);

    public static Task<List<string>> CheckRowsAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT result, coalesce(reason_code, ''), due_on::text, (checked_at IS NOT NULL)::text, id::text FROM app.credential_check WHERE user_id = @u ORDER BY requested_at", ("u", user)));

    public static async Task<Guid> InsertCheckAsync(TestDatabase fx, Guid org, Guid user, string dueOn = "2027-02-01", string result = "pending")
    {
        var id = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO app.credential_check (org_id, id, user_id, kind, due_on, requested_at, result, created_by, updated_by)
            VALUES (@o, @i, @u, 'authenticator_app', @d::date, now(), @r, @u, @u)
            """, ("o", org), ("i", id), ("u", user), ("d", dueOn), ("r", result));
        return id;
    }

    // ------------------------------------------------------------------------------------------- notices


    public static Task<long> NoticesOfTypeAsync(TestDatabase fx, Guid org, string type) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = @t", ("t", type));

    public static Task<string> NoticeTextAsync(TestDatabase fx, Guid org, string type) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(to_jsonb(n)::text, ' | '), '') FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = @t
            """, ("t", type)));

    // ------------------------------------------------------------------------------------------- packets and exports (E7, E8)

    public static Dictionary<string, object?> SetBody(object filter, string from = "2027-01-01", string to = "2027-01-31") => new()
    {
        ["kind"] = "record_packet", ["entityType"] = "inspection_set", ["entityId"] = null, ["formats"] = new[] { "readable", "electronic" }, ["deliveredTo"] = null,
        ["from"] = from, ["to"] = to, ["filter"] = filter,
    };

    public static Task<HttpResponseMessage> RequestSetAsync(ApiClient c, object filter, string? op = null) => R9Calc.OpPostAsync(c, R2Pack.Exports, SetBody(filter), op);

    /// <summary>A set requested, the queue run, the ZIP read (null when not ready); (packet id, job view, entries).</summary>
    public static async Task<(Guid Id, JsonObject Job, Dictionary<string, byte[]>? Zip)> SetAsync(R9Calc.Ctx x, ApiClient c, object filter)
    {
        var id = R9Calc.Id(await R9Calc.OkAsync(await RequestSetAsync(c, filter), "request an inspection_set"));
        JsonObject job = [];
        for (var i = 0; i < 6; i++)
        {
            await R7.RunQueueAsync(x.Org);
            job = await R9Calc.OkAsync(await c.GetAsync($"{R2Pack.Exports}/{id}"), "GET packet");
            if (Run6.R4Fix.IsReady(job) || Run6.R4Fix.IsFailed(job)) break;
        }

        if (!Run6.R4Fix.IsReady(job)) return (id, job, null);
        var res = await c.GetAsync($"{R2Pack.Exports}/{id}/file");
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"packet file: 200, got {(int)res.StatusCode}");
        return (id, job, await Run6.R4Fix.UnzipAsync(await res.Content.ReadAsByteArrayAsync()));
    }

    public static async Task<Dictionary<string, byte[]>> SingleExportAsync(ApiClient c, Guid record)
    {
        var export = await R9Calc.OkAsync(await c.PostAsync(R2Pack.Exports, new { kind = "single_record", entityType = "pack_record", entityId = record, formats = new[] { "readable", "electronic" } }), "single-record export");
        return await R2.DownloadExportAsync(c, R9Calc.Id(export));
    }

    public static JsonObject Manifest(Dictionary<string, byte[]> zip)
    {
        Assert.True(zip.ContainsKey("manifest.json"), "manifest.json: " + string.Join(", ", zip.Keys));
        return (JsonNode.Parse(Encoding.UTF8.GetString(zip["manifest.json"])) as JsonObject)!;
    }

    /// <summary>The verify.json rows (an array or {signatures: [...]}), found at the root of the ZIP or under any folder.</summary>
    public static JsonObject[] VerifyRows(Dictionary<string, byte[]> zip)
    {
        var names = zip.Keys.Where(k => k == "verify.json" || k.EndsWith("/verify.json", StringComparison.Ordinal)).ToList();
        Assert.True(names.Count > 0, "verify.json is in the copy: " + string.Join(", ", zip.Keys));
        return [.. names.SelectMany(n => JsonNode.Parse(Encoding.UTF8.GetString(zip[n])) switch
        {
            JsonArray a => a.OfType<JsonObject>(),
            JsonObject o when o["signatures"] is JsonArray s => s.OfType<JsonObject>(),
            _ => [],
        })];
    }

    /// <summary>The signatures.csv rows as dictionaries (header row = keys; RFC 4180 quoting).</summary>
    public static List<Dictionary<string, string>> CsvRows(Dictionary<string, byte[]> zip)
    {
        var names = zip.Keys.Where(k => k == "signatures.csv" || k.EndsWith("/signatures.csv", StringComparison.Ordinal)).ToList();
        Assert.True(names.Count > 0, "signatures.csv is in the copy: " + string.Join(", ", zip.Keys));
        var rows = new List<Dictionary<string, string>>();
        foreach (var n in names)
        {
            var lines = Parse(Encoding.UTF8.GetString(zip[n]).TrimStart('﻿'));
            if (lines.Count == 0) continue;
            rows.AddRange(lines.Skip(1).Where(l => l.Count == lines[0].Count).Select(l => lines[0].Zip(l).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal)));
        }

        return rows;
    }

    private static List<List<string>> Parse(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else cell.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { row.Add(cell.ToString()); cell.Clear(); }
            else if (ch == '\n' || ch == '\r')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString());
                cell.Clear();
                if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
                row = [];
            }
            else cell.Append(ch);
        }

        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row); }
        return rows;
    }

    public static string Text(Dictionary<string, byte[]> zip) => string.Join("\n", zip.Values.Select(b => Encoding.UTF8.GetString(b)));

    public static long ManifestCount(JsonObject manifest, string key) => R7.N(manifest["counts"], key);

    public static Task<HttpResponseMessage> VerifyPacketAsync(ApiClient c, Guid packet) => R9Calc.OpPostAsync(c, $"{Packets}/{packet}/verify", new { });

    /// <summary>The disk path of the stored packet ZIP (file_object attached to the job), under the QA files root.</summary>
    public static async Task<string> PacketPathAsync(TestDatabase fx, Guid org, Guid packet)
    {
        var key = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT storage_key FROM app.file_object WHERE attached_to_id = @j AND status = 'stored' ORDER BY created_at DESC LIMIT 1", ("j", packet)));
        var path = Path.Combine(TestEnvironment.FilesRoot, key.Replace('/', Path.DirectorySeparatorChar));
        Assert.StartsWith(TestEnvironment.QaScratch, path, StringComparison.OrdinalIgnoreCase);
        return path;
    }

    // ------------------------------------------------------------------------------------------- reads

    public static JsonObject[] Rows(JsonNode? body) =>
        body switch
        {
            JsonArray a => [.. a.OfType<JsonObject>()],
            JsonObject o when o["rows"] is JsonArray r => [.. r.OfType<JsonObject>()],
            JsonObject o when o["items"] is JsonArray i => [.. i.OfType<JsonObject>()],
            _ => [],
        };

    public static async Task<JsonObject[]> GetRowsAsync(ApiClient c, string path)
    {
        var res = await c.GetAsync(path);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET {path}: expected 200, got {(int)res.StatusCode}: {text}");
        return Rows(JsonNode.Parse(text));
    }

    /// <summary>R7.P semantics: a key read in camelCase or snake_case.</summary>
    public static string? Str(JsonNode? o, string snake) => R7.S(o, snake);

    public static string D27(int month, int day) => new DateOnly(2027, month, day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static Task<DateTimeOffset> DbNowAsync(TestDatabase fx) => R7.DbNowAsync(fx);

    // ------------------------------------------------------------------------------------------- services driven as another actor kind (PD10, spec 7)

    /// <summary>
    /// <paramref name="typeName"/>.<paramref name="method"/> run in a unit of work of <paramref name="org"/> as <paramref name="kind"/>: Guid
    /// parameters take <paramref name="id"/>, an IPAddress is null, a CancellationToken None, any other parameter is built from
    /// <paramref name="request"/> (camelCase). The exception thrown (unwrapped), or null. Missing type or method fails the test (red).
    /// </summary>
    public static async Task<Exception?> ActAsync(Guid org, Wrenchwell.SharedKernel.ActorKind kind, Guid actorId, string typeName, string method, Guid? id, object request)
    {
        foreach (var asm in new[] { "Wrenchwell.Modules.Retention", "Wrenchwell.Modules.Work", "Wrenchwell.Modules.Identity" })
        {
            try
            {
                System.Reflection.Assembly.Load(asm);
            }
            catch (FileNotFoundException)
            {
            }
        }

        var type = TypeNamed(typeName);
        Assert.True(type is not null, $"the service {typeName} exists (spec 7)");
        var m = type!.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).Where(x => x.Name == method).OrderByDescending(x => x.GetParameters().Length).FirstOrDefault();
        Assert.True(m is not null, $"{typeName}.{method} exists (spec 7)");
        var web = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var json = System.Text.Json.JsonSerializer.Serialize(request, web);
        var ex = await Record.ExceptionAsync(() => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Wrenchwell.Hosting.IUnitOfWork>(JobServices).RunAsync(org, async sp =>
        {
            var actor = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Wrenchwell.SharedKernel.ActorContext>(sp);
            actor.ActorKind = kind;
            actor.ActorId = actorId;
            actor.ActorName = "QA " + kind;
            actor.Source = "qa-r15-r3";
            var svc = sp.GetService(type) ?? Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance(sp, type);
            var args = m!.GetParameters().Select(p => p.ParameterType == typeof(Guid) ? id ?? Guid.Empty
                : p.ParameterType == typeof(CancellationToken) ? CancellationToken.None
                : p.ParameterType == typeof(IPAddress) ? null
                : System.Text.Json.JsonSerializer.Deserialize(json, p.ParameterType, web)).ToArray();
            await (Task)m.Invoke(svc, args)!;
            return 0;
        }));
        return ex is System.Reflection.TargetInvocationException t ? t.InnerException : ex;
    }
}
