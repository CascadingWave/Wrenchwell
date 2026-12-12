using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R4b helpers (signatures, safety panel, permits, start gate, technician my-work and execute: WOM-25, WOM-51, WOM-26,
/// WOM-27, WOM-16, MOB-26; D8, D9). Contract: Runs/Run3/work/dev_scratch/briefs/R4b_contract.md (F61-F67, API summary, events) and
/// FunctionalSpec_Wrenchwell_Checklists_v1 sections 8, 10, 12, 13; WorkOrders spec 6.1 WO9, 9.1, 11. Builds on the R4a API
/// (R4aQa C1-C14). Everything new is reached through HTTP, SQL text or reflection, so this project compiles before the round
/// exists (red). Plain static methods (no extension methods) so no name collides with the R1-R4a helpers of this namespace.
///
/// Assumptions encoded (QA; the contract fixes tables, codes and events but not every route or JSON name - the Developer rules at
/// Gate 3 if they differ; each assumption lives here once):
/// D1. Signing (F63, F64): POST /signatures {subjectType, subjectId, meaning, signerRole?, credential?, pin?, secondFactor?, occurredAt?}
///     with X-Client-Operation-Id answers 201 with the signature view {id, subjectType, subjectId, signerUserId, signerName, signerRole,
///     meaning, level simple|part11, authMethod session|credential|pin|credential_and_second_factor, deviceClass personal|shared,
///     signedAt, occurredAt, recordHash, state signed|superseded, changedAfterSigning}; a replay of the same operation id answers
///     the same signature (201 or 200), never a second row. "meaning" carries the step's meaning as R4a stores it (the R4a tests
///     send "Completed"); credential = the person's password; secondFactor = a 6-digit authenticator code.
///     Refusals: a missing factor 422 (any code); a wrong credential, PIN or code 422 code signature_credential_invalid with a
///     generic message (never echoing the input); throttled 429 code signature_throttled with a Retry-After header; no sign
///     permission 403; a machine caller (service account key) 401/403; another organization's subject 404.
/// D2. GET /signatures/{id} answers the view of D1; changedAfterSigning is true (or the body carries "Record changed after signing -
///     see addenda") when the live subject content no longer hashes to recordHash.
/// D3. GET /signature-policy?subjectType=&subjectId= answers {level, deviceClass, requires: string[] (subset of credential, pin,
///     second_factor; empty = confirm only), meanings: [...]} for the caller's session.
/// D4. Rule data (F62, F63): the organization's own approved version of rule set "workorders.signature" with the keys below (the
///     platform version carries the defaults: shared idle 10 minutes; part11 off). Tests always set every key they rely on.
/// D5. Shared device (F62): POST /auth/sign-in gains "sharedDevice" (bool; absent = false) carried through the MFA steps to the
///     session; a badge session is shared as well. The signing window of a shared session closes after signature.shared_idle_minutes
///     of inactivity: the next signing answers 401 (sign in again) and stores nothing.
/// D6. Work order view (F65) gains "safety": {items: [{id, kind hazard|ppe|permit|loto, text, required, permitTemplateId,
///     documentRevisionId, newerRevisionExists}], acknowledged, acknowledgedBy, acknowledgedAt, permits: [{id, permitTemplateId,
///     name, permitNumber, issuedAt, expiresAt, status current|expired|cancelled, current}], gate: {ready, missing: [{kind, name,
///     hard, message}]}}.
/// D7. Safety panel edit: PUT /work-orders/{id}/safety-items {items: [safety item as R4aQa.Safety], rowVersion (the order's)} while not
///     started (200 the view); after start 409. Acknowledge: POST /work-orders/{id}/safety-ack {occurredAt?} with
///     X-Client-Operation-Id answers 200 or 201; the acknowledgement has no change or delete route (405/404/409 with "addendum").
/// D8. Permits: POST /work-orders/{id}/permits {permitTemplateId, permitNumber, issuedAt, expiresAt} answers 201 {id, ...};
///     cancel: PUT /work-orders/{id}/permits/{permitId} {status "cancelled", reason, rowVersion?} answers 200.
/// D9. Start (WO9) body gains "gateReason". Hard blocks answer 409 wo_gate_blocked whose body names what is missing (permit name,
///     step label, the acknowledgement) and a reason never overrides them; a soft block without a reason answers 409 (or 422) naming
///     what is missing; with a reason the start proceeds.
/// D10. Notification types: work_order_gate_override (soft override), work_order_permit_expired (PermitExpiryJobs, once per permit),
///     signature.failures (to the organization's administrators at signature.failures_notice_count failures).
/// D11. My work (F66): GET /work/my?tab=assigned|unassigned|recent answers {items: [{id, number, title, ...}]} (or a bare array);
///     the contract leaves "/work/my or /work-orders?assignee=me" to the builder - this is the QA pick, ruled at Gate 3.
/// D12. Jobs: PermitExpiryJobs is a Worker type (Wrenchwell.Hosting or Wrenchwell.Modules.Work) with the R3b job shape (R3bQa B10).
/// D13. Tables (F61): app.signature (subject_type, subject_id, signer_user_id, signer_name, level, auth_method, device_class,
///     record_hash, state), app.work_order_safety_ack (work_order_id, user_id, snapshot jsonb), app.work_order_permit
///     (work_order_id, permit_template_id, permit_number, expires_at, status); app.work_order_step.signature_id (R4a column) is set
///     when a signature step is signed.
/// </summary>
public static class R4bQa
{
    public const string Base = WoQa.Base;
    public const string Signatures = "/api/v1/signatures";
    public const string Policy = "/api/v1/signature-policy";
    public const string MyWork = "/api/v1/work/my";
    public const string OpHeader = R4aQa.OpHeader;

    public const string RuleSet = "workorders.signature";
    public const string KeySharedIdle = "signature.shared_idle_minutes";
    public const string KeyThrottleCount = "signature.failure_throttle_count";
    public const string KeyWindow = "signature.failure_window_minutes";
    public const string KeyThrottleSeconds = "signature.throttle_seconds";
    public const string KeyNoticeCount = "signature.failures_notice_count";
    public const string KeyPart11 = "signature.part11_enabled";

    public const string Signed = "workorders.signature.signed";
    public const string AttemptFailed = "workorders.signature.attempt_failed";
    public const string Acknowledged = "workorders.safety.acknowledged";
    public const string PanelEdited = "workorders.workorder.safety_panel_edited";
    public const string GateOverridden = "workorders.workorder.gate_overridden";
    public const string StartBlocked = "workorders.workorder.start_blocked";
    public const string PermitAdded = "workorders.permit.added";
    public const string PermitCancelled = "workorders.permit.cancelled";
    public const string PermitExpired = "workorders.permit.expired";

    public const string NoticeGateOverride = "work_order_gate_override";
    public const string NoticePermitExpired = "work_order_permit_expired";
    public const string NoticeSignatureFailures = "signature.failures";
    public const string PermitJob = "PermitExpiryJobs";
    public const string ChangedMessage = "Record changed after signing - see addenda";

    // ------------------------------------------------------------------------------------------- people with a kept authenticator secret

    /// <summary>A signed-in person whose authenticator secret is kept, so the test can produce second-factor codes (D1).</summary>
    public sealed class Person(Guid id, string email, string name, ApiClient client, byte[] secret, long lastStep)
    {
        public Guid Id { get; } = id;
        public string Email { get; } = email;
        public string Name { get; } = name;
        public ApiClient Client { get; set; } = client;
        public byte[] Secret { get; } = secret;
        public long LastStep { get; set; } = lastStep;
    }

    private static long StepNow() => Totp.StepAt(DateTimeOffset.UtcNow);

    private static async Task AwayFromStepEdgeAsync()
    {
        var stepMs = Totp.StepSeconds * 1000L;
        var into = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % stepMs;
        if (into > stepMs - 4000) await Task.Delay(TimeSpan.FromMilliseconds(stepMs - into + 500));
    }

    /// <summary>A fresh code for a step never used before by this person (the server refuses a replayed step); waits when needed.</summary>
    public static async Task<string> NextCodeAsync(Person p)
    {
        await AwayFromStepEdgeAsync();
        var step = Math.Max(p.LastStep + 1, StepNow());
        while (step > StepNow() + 1) await Task.Delay(TimeSpan.FromSeconds(1));
        p.LastStep = step;
        return Totp.Code(p.Secret, step);
    }

    /// <summary>
    /// A new user of a baseline role signed in through the full enrolment flow on a personal or (D5) shared-device session,
    /// keeping the authenticator secret. <paramref name="sites"/> empty = all sites.
    /// </summary>
    public static async Task<Person> PersonAsync(TestDatabase fx, WoQa.Ctx x, string role, string who, bool shared = false, params Guid[] sites)
    {
        var email = $"{who}.{Guid.NewGuid():N}"[..24].ToLowerInvariant() + $"@{x.O.Org.Code}.test";
        var name = $"{who} {Guid.NewGuid().ToString("N")[..4]}";
        var id = await fx.CreateUserAsync(x.Org, name, email, WoQa.Roles(role), sites.Length == 0 ? null : sites);
        var c = new ApiClient(fx.Api);
        var body = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/sign-in", SignInBody(x, email, fx.Password, shared)));
        Assert.Equal("mfa_enrolment_required", (string?)body["status"]);
        var ticket = (string)body["ticket"]!;
        var start = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket }));
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        await AwayFromStepEdgeAsync();
        var step = StepNow();
        var confirm = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/mfa/enrol/confirm", new { ticket, enrolmentId = (string)start["enrolmentId"]!, code = Totp.Code(secret, step) }));
        Assert.True((bool)confirm["signedIn"]!);
        Assert.True(c.HasSession, "enrol/confirm sets the session cookie");
        return new Person(id, email, name, c, secret, step);
    }

    /// <summary>A second sign-in of the person (password then authenticator code) on a new client; returns the new client.</summary>
    public static async Task<ApiClient> SignInAgainAsync(TestDatabase fx, WoQa.Ctx x, Person p, bool shared)
    {
        var c = new ApiClient(fx.Api);
        var body = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/sign-in", SignInBody(x, p.Email, fx.Password, shared)));
        Assert.Equal("mfa_required", (string?)body["status"]);
        var verified = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/mfa/verify", new { ticket = (string)body["ticket"]!, code = await NextCodeAsync(p), recoveryCode = (string?)null }));
        Assert.Equal("signed_in", (string?)verified["status"]);
        return c;
    }

    /// <summary>The sign-in body; the D5 flag is sent only when true, so the personal path is the unchanged R1-R4a body.</summary>
    public static object SignInBody(WoQa.Ctx x, string email, string password, bool shared) =>
        shared ? new { organization = x.O.Org.Code, email, password, sharedDevice = true } : new { organization = x.O.Org.Code, email, password };

    // ------------------------------------------------------------------------------------------- rule data (D4)

    /// <summary>The organization's own approved version of rule set workorders.signature with every key (in force since yesterday).</summary>
    public static async Task SignatureRulesAsync(TestDatabase fx, WoQa.Ctx x, bool part11 = false, int sharedIdleMinutes = 10, int throttleCount = 3,
        int windowMinutes = 10, int throttleSeconds = 60, int noticeCount = 5)
    {
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, uuidv7(), @n, 1, 'QA organization signature rule', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", x.Org), ("n", RuleSet), ("a", x.O.Admin2Id), ("c", x.O.Org.AdminId));
        foreach (var (key, value, unit) in new (string, decimal, string)[]
                 {
                     (KeySharedIdle, sharedIdleMinutes, "minutes"), (KeyThrottleCount, throttleCount, "failed attempts"), (KeyWindow, windowMinutes, "minutes"),
                     (KeyThrottleSeconds, throttleSeconds, "seconds"), (KeyNoticeCount, noticeCount, "failed attempts"),
                 })
        {
            await fx.SuperExecAsync("""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
                SELECT @o, uuidv7(), s.id, @k, 'number', @v, @u, 'QA organization signature rule', current_date - 1, @c, @c
                FROM rules.rule_set s WHERE s.org_id = @o AND s.name = @n
                """, ("o", x.Org), ("k", key), ("v", value), ("u", unit), ("c", x.O.Org.AdminId), ("n", RuleSet));
        }

        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_bool, citation, effective_from, created_by, updated_by)
            SELECT @o, uuidv7(), s.id, @k, 'bool', @v, 'QA organization signature rule', current_date - 1, @c, @c
            FROM rules.rule_set s WHERE s.org_id = @o AND s.name = @n
            """, ("o", x.Org), ("k", KeyPart11), ("v", part11), ("c", x.O.Org.AdminId), ("n", RuleSet));
    }

    // ------------------------------------------------------------------------------------------- signing (D1-D3)

    public static object SignBody(string subjectType, Guid subjectId, string meaning = "Completed", string? credential = null, string? pin = null, string? secondFactor = null,
        string? signerRole = null) =>
        new { subjectType, subjectId, meaning, signerRole, credential, pin, secondFactor, occurredAt = (DateTimeOffset?)null };

    public static Task<HttpResponseMessage> SignAsync(ApiClient c, object body, string? op = null) =>
        R4aQa.WithOpAsync(c, op ?? Guid.CreateVersion7().ToString(), () => c.PostAsync(Signatures, body));

    public static Task<HttpResponseMessage> SignStepAsync(ApiClient c, Guid step, string? credential = null, string? pin = null, string? secondFactor = null, string? op = null) =>
        SignAsync(c, SignBody("work_order_step", step, credential: credential, pin: pin, secondFactor: secondFactor), op);

    public static async Task<JsonObject> SignedAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"{what}: expected 201, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    public static Task<HttpResponseMessage> SignatureAsync(ApiClient c, Guid id) => c.GetAsync($"{Signatures}/{id}");

    public static async Task<JsonObject> PolicyAsync(ApiClient c, Guid? step = null) =>
        await WoQa.OkAsync(await c.GetAsync(step is { } s ? $"{Policy}?subjectType=work_order_step&subjectId={s}" : Policy), "GET signature policy");

    public static string[] Requires(JsonObject policy) => policy["requires"] is JsonArray a ? [.. a.Select(n => (string)n!)] : [];

    // ------------------------------------------------------------------------------------------- safety panel, permits, start (D6-D9)

    public static JsonObject Safety(JsonObject view)
    {
        Assert.True(view["safety"] is JsonObject, $"the work order view carries 'safety' (D6): {view.ToJsonString()}");
        return view["safety"]!.AsObject();
    }

    public static JsonObject[] SafetyItems(JsonObject view) => Safety(view)["items"] is JsonArray a ? [.. a.Select(n => n!.AsObject())] : [];

    public static JsonObject[] Permits(JsonObject view) => Safety(view)["permits"] is JsonArray a ? [.. a.Select(n => n!.AsObject())] : [];

    public static Task<HttpResponseMessage> AckAsync(ApiClient c, Guid wo, string? op = null) =>
        R4aQa.WithOpAsync(c, op ?? Guid.CreateVersion7().ToString(), () => c.PostAsync($"{Base}/{wo}/safety-ack", new { occurredAt = (DateTimeOffset?)null }));

    public static async Task AckOkAsync(ApiClient c, Guid wo, string? op = null)
    {
        var res = await AckAsync(c, wo, op);
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"acknowledge: expected 200/201, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
    }

    public static async Task<HttpResponseMessage> PutSafetyItemsAsync(ApiClient c, Guid wo, object[] items, ApiClient? rvFrom = null) =>
        await c.PutAsync($"{Base}/{wo}/safety-items", new { items, rowVersion = WoQa.Rv(await WoQa.ViewAsync(rvFrom ?? c, wo)) });

    public static object PermitBody(Guid template, string? number = "HW-0098", DateTimeOffset? issuedAt = null, DateTimeOffset? expiresAt = null) =>
        new { permitTemplateId = template, permitNumber = number, issuedAt = issuedAt ?? DateTimeOffset.UtcNow.AddMinutes(-5), expiresAt = expiresAt ?? DateTimeOffset.UtcNow.AddHours(8) };

    public static Task<HttpResponseMessage> AddPermitAsync(ApiClient c, Guid wo, object body) => c.PostAsync($"{Base}/{wo}/permits", body);

    public static async Task<Guid> PermitAsync(ApiClient c, Guid wo, Guid template, string number = "HW-0098", DateTimeOffset? expiresAt = null) =>
        WoQa.Id(await R3.CreatedJsonAsync(await AddPermitAsync(c, wo, PermitBody(template, number, expiresAt: expiresAt))));

    public static Task<HttpResponseMessage> CancelPermitAsync(ApiClient c, Guid wo, Guid permit, string? reason = "Work scope changed") =>
        c.PutAsync($"{Base}/{wo}/permits/{permit}", new { status = "cancelled", reason });

    public static async Task<HttpResponseMessage> StartAsync(ApiClient c, Guid wo, string? gateReason = null, ApiClient? rvFrom = null) =>
        await WoQa.MoveAsync(c, wo, new
        {
            transition = "start", rowVersion = await R3bQa.RvAsync(rvFrom ?? c, wo), reasonId = (Guid?)null, reasonText = (string?)null, occurredAt = (DateTimeOffset?)null,
            lateReason = (string?)null, scheduledStart = (DateTimeOffset?)null, gateReason,
        });

    /// <summary>A legally required (hard) or internal (soft) permit template made by the administrator (R4a C12).</summary>
    public static async Task<(Guid Id, string Name)> PermitTemplateAsync(ApiClient admin, string name, bool legallyRequired)
    {
        var unique = R4aQa.Unique(name);
        var made = await R3.CreatedJsonAsync(await admin.PostAsync(R4aQa.PermitTemplates, R4aQa.NewPermitTemplate(unique, legallyRequired)));
        return (WoQa.Id(made), unique);
    }

    /// <summary>A published checklist template with the given steps and safety items (made by the administrator).</summary>
    public static Task<(Guid Template, Guid Version)> TemplateAsync(WoQa.Ctx x, string name, IEnumerable<Dictionary<string, object?>> steps, object[]? safety = null) =>
        R4aQa.PublishedAsync(x.Admin, R4aQa.Unique(name), steps, safety: safety);

    /// <summary>An Approved order on the plain asset carrying the template, assigned to <paramref name="assignee"/> (when given).</summary>
    public static async Task<Guid> AssignedOrderAsync(TestDatabase fx, WoQa.Ctx x, Guid template, Guid? assignee, string title = "Replace seal on transfer pump 2")
    {
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved", R4aQa.With(WoQa.NewWo(x, title: title, type: x.TypeRoutinePm, description: "Seal leaking at drive end"), template));
        if (assignee is { } a) await R3bQa.AssignOkAsync(x.Admin, wo, [a]);
        return wo;
    }

    // ------------------------------------------------------------------------------------------- my work (D11)

    public static async Task<JsonObject[]> MyWorkAsync(ApiClient c, string tab)
    {
        var res = await c.GetAsync($"{MyWork}?tab={tab}");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET my work {tab}: expected 200, got {(int)res.StatusCode}: {text}");
        var node = JsonNode.Parse(text);
        var items = node is JsonArray arr ? arr : node!["items"]!.AsArray();
        return [.. items.Select(n => n!.AsObject())];
    }

    public static async Task<Guid[]> MyWorkIdsAsync(ApiClient c, string tab) =>
        [.. (await MyWorkAsync(c, tab)).Select(o => Guid.Parse((string?)o["workOrderId"] ?? (string)o["id"]!))];

    /// <summary>Every property name in a JSON tree that names a cost, rate or total (WOM-16-AC3, MOB-26-AC2: omitted, not hidden).</summary>
    public static List<string> MoneyKeys(JsonNode? node, string path = "$")
    {
        var found = new List<string>();
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                {
                    if (Regex.IsMatch(k, "(?i)cost|^rates?$|Rate$|^total|Total$|^amount|Amount$")) found.Add($"{path}.{k}");
                    found.AddRange(MoneyKeys(v, $"{path}.{k}"));
                }

                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++) found.AddRange(MoneyKeys(a[i], $"{path}[{i}]"));
                break;
        }

        return found;
    }

    // ------------------------------------------------------------------------------------------- database reads (as ww_app in the org's scope)

    public static Task<long> SignatureRowsAsync(TestDatabase fx, Guid org, Guid subject) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.signature WHERE subject_id = @s", ("s", subject));

    /// <summary>"signer_name|level|auth_method|device_class|state|subject_type|signer_user_id|record_hash set" of a signature row.</summary>
    public static Task<string> SignatureRowAsync(TestDatabase fx, Guid org, Guid signature) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT signer_name || '|' || level || '|' || auth_method || '|' || device_class || '|' || state || '|' || subject_type || '|' || signer_user_id::text
                || '|' || (record_hash IS NOT NULL)::text
            FROM app.signature WHERE id = @s
            """, ("s", signature)));

    /// <summary>"result|signature_id set" of a step row.</summary>
    public static Task<string> StepSignatureAsync(TestDatabase fx, Guid org, Guid step) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT result || '|' || (signature_id IS NOT NULL)::text FROM app.work_order_step WHERE id = @s", ("s", step)));

    /// <summary>Audit events of an action on the order, its steps, its signatures, acknowledgements or permits, or done by/about <paramref name="user"/>.</summary>
    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid wo, Guid? user = null) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a AND (
                entity_id = @w
                OR entity_id IN (SELECT id FROM app.work_order_step WHERE work_order_id = @w)
                OR entity_id IN (SELECT id FROM app.signature WHERE subject_id = @w OR subject_id IN (SELECT id FROM app.work_order_step WHERE work_order_id = @w))
                OR entity_id IN (SELECT id FROM app.work_order_safety_ack WHERE work_order_id = @w)
                OR entity_id IN (SELECT id FROM app.work_order_permit WHERE work_order_id = @w)
                OR (@u::uuid IS NOT NULL AND (entity_id = @u OR actor_id = @u)))
            """, ("a", action), ("w", wo), ("u", user));

    /// <summary>All text (old, new, reason) of the audit events of an action as <see cref="AuditAsync"/> finds them.</summary>
    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid wo, Guid? user = null) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | '), '')
            FROM audit.audit_event WHERE action = @a AND (
                entity_id = @w
                OR entity_id IN (SELECT id FROM app.work_order_step WHERE work_order_id = @w)
                OR entity_id IN (SELECT id FROM app.signature WHERE subject_id = @w OR subject_id IN (SELECT id FROM app.work_order_step WHERE work_order_id = @w))
                OR entity_id IN (SELECT id FROM app.work_order_safety_ack WHERE work_order_id = @w)
                OR entity_id IN (SELECT id FROM app.work_order_permit WHERE work_order_id = @w)
                OR (@u::uuid IS NOT NULL AND (entity_id = @u OR actor_id = @u)))
            """, ("a", action), ("w", wo), ("u", user)));

    public static Task<long> AcksAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_safety_ack WHERE work_order_id = @w", ("w", wo));

    /// <summary>"user_id|snapshot text" of the order's newest acknowledgement.</summary>
    public static Task<string> AckRowAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT user_id::text || '|' || snapshot::text FROM app.work_order_safety_ack WHERE work_order_id = @w ORDER BY recorded_at DESC, id DESC LIMIT 1", ("w", wo)));

    public static Task<string> PermitStatusAsync(TestDatabase fx, Guid org, Guid permit) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_order_permit WHERE id = @p", ("p", permit)));

    /// <summary>Moves a permit's issue and expiry into the past (an expired permit: "has expired" without waiting).</summary>
    public static Task ExpirePermitInDbAsync(TestDatabase fx, Guid org, Guid permit) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c,
            "UPDATE app.work_order_permit SET issued_at = now() - interval '10 hours', expires_at = now() - interval '1 hour', row_version = row_version + 1 WHERE id = @p",
            ("p", permit)), commit: true);

    /// <summary>Notifications of a type to a user (any subject).</summary>
    public static Task<long> NoticesToAsync(TestDatabase fx, Guid org, string type, Guid user) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND n.recipient_user_id = @u
            """, ("t", type), ("u", user));

    /// <summary>Notifications of a type about the order or any of its permits.</summary>
    public static Task<long> OrderNoticesAsync(TestDatabase fx, Guid org, string type, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND (n.subject_record_id = @w OR n.subject_record_id IN (SELECT id FROM app.work_order_permit WHERE work_order_id = @w))
            """, ("t", type), ("w", wo));

    /// <summary>Moves a person's open sessions back by <paramref name="minutes"/> (the idle simulation of Run2/IdleGapTests).</summary>
    public static Task IdleAsync(TestDatabase fx, Guid org, Guid user, int minutes) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, $"""
            UPDATE app.session SET started_at = started_at - interval '{minutes} minutes', last_activity_at = last_activity_at - interval '{minutes} minutes',
                idle_expires_at = idle_expires_at - interval '{minutes} minutes', row_version = row_version + 1
            WHERE user_id = @u AND ended_at IS NULL
            """, ("u", user)), commit: true);

    public static async Task<string> TextAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();
}
