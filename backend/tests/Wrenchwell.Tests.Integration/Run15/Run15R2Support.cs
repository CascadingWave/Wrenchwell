using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 round R2 QA helpers (Pack D ceremony, identity and authority: REC-15 to REC-22, REC-24 to REC-30), written red first: routes are JSON
/// over HTTP, the new table SQL text, nothing names a C# type the round adds (the project compiles before the round exists). Synthetic data only.
/// Reuses R15 (R1), R3Sig and R2Pack (the test_pack fixture, test_pack_slotted_action slots 1 authored, 2 reviewed, 3 approved, all required),
/// R12Pack (a fresh fixture pack per test, written from <see cref="SlotsFixture"/>) and R9Clk (ONE mutable clock; the entries' dates run on
/// 2027-01-18, R3Sig.Day16). The Developer's G3.2/G3.3 rulings govern the R2 spec where they differ (SA7 to SA13, F1602, F1603, F1605, F1606,
/// F1620). QA contracts (each lives here once; the Developer honours them or raises them at Gate 4):
/// C1. Codes and texts (spec 4): signature_second_factor_unavailable, signature_badge_session_not_allowed, signature_delegate_not_allowed,
///     signature_credential_reset_pending, signature_device_not_allowed (403 each, none counted as a failed attempt: no *.signature.attempt_failed
///     row), identity_attestation_required (422), signature_identity_unverified (403), template_required (403, the refusal row names the codes),
///     pack_not_active (409). The code is matched in the body (snake or kebab), RefusedAsync of R9Calc.
/// C2. Credential requests (F1602, R3 names): POST /api/v1/credential-requests {targetUserId, kind password_recall|second_factor_reset, reason}
///     with X-Client-Operation-Id answers 2xx {id, status pending|applied, kind, targetUserId, targetIsSigner, singleAdministrator}; POST
///     .../{id}/approve {} answers 2xx {id, status applied}; .../{id}/reject {reason}, .../{id}/withdraw {reason} (requester only) answer 2xx;
///     GET /credential-requests?status= {items} and GET /credential-requests/{id}. Refusals: credential_self_target 422 (target = caller),
///     request_already_pending 409, request_not_pending 409, request_expired 409, second_administrator_required 409 (the requester approves; a
///     target approving a request about herself is refused 403 or 409 and nothing changes). Another organization's ids answer the unknown 404.
///     Events identity.credentialreset.requested|approved|rejected|withdrawn|applied|refused. A pending request notifies the approver pool with
///     a notification whose type code starts with "credential" (R2 spec credential_reset_pending or R3's name); the sole-administrator apply
///     notifies the administrators the same way. The row is app.credential_reset_request (M266, Database Engineer, on disk).
/// C3. must_change (F1603, every tenant): a person whose credential.must_change is true gets status password_expired with a change ticket at
///     sign-in; POST /auth/password-expired {ticket, newPassword, code} accepts the change (2xx) and clears must_change; a signing in a live
///     session while must_change is true is 403 signature_credential_reset_pending.
/// C4. Settings write (F1605, the fleet pattern FleetEndpoints.cs:70-77): PUT /api/v1/regulated-records/settings/{key} {siteId?, value, reason,
///     effectiveFrom} answers 2xx {id, status draft}; POST /regulated-records/settings/{id}/approve by another administrator; /withdraw {reason}.
///     Keys regulated_records.signing_device_check (off|ranges|registered_devices) and regulated_records.signing_ranges (list of ranges).
/// C5. Reads (spec 4.4): GET /pack-records/{id}/signature-slots items carry callerMaySign (authority of the caller now: the sign verb at the
///     record's site and, for a slot with slot_templates, one of its templates by assignment there) and requiredTemplates (the slot's template
///     codes, empty when none); GET /users/{id} carries identityAttestation {methodCode, methodLabel, verifiedOn, verifiedByName, status} (null
///     when none); GET /regulated-records/settings carries the signers without an attestation (their user ids appear in the answer) and
///     certificationLetter (null when none).
/// C6. Delegation (REC-19, RC5): the sign route keeps its pack_records.sign gate; a caller refused it who is an active delegate for pack_records
///     answers 403 with signature_delegate_not_allowed, a records.signature.refused row naming the caller and the pipeline's
///     security.access_denied row (both rows, PD10 fail closed).
/// C7. Badge session (REC-18): a real badge sign-in (BadgeSignerAsync: an operator-and-driver user whose Operator and Driver role the harness
///     widens with pack_records verbs; a session merely re-labelled shared_device is ended by the session check, MfaAndSessions.cs:218). A
///     passkey-only person (REC-15) is simulated by turning the person's authenticator factor into kind 'passkey' (no active authenticator_app).
/// C8. With regulated_records on, the Part 11 signers of these tests hold an identity attestation (REC-25 backstop) recorded by administrator B,
///     and people are created before the pack is switched on (the grant-time guard of REC-25 never refuses the fixture).
/// </summary>
public static class R15b
{
    public const string V1 = "/api/v1";
    public const string CredReq = V1 + "/credential-requests";
    public const string RrSettings = V1 + "/regulated-records/settings";
    public const string Delegations = V1 + "/delegations";

    // codes (C1, C2)
    public const string SecondFactorUnavailable = "signature_second_factor_unavailable";
    public const string BadgeNotAllowed = "signature_badge_session_not_allowed";
    public const string DelegateNotAllowed = "signature_delegate_not_allowed";
    public const string ResetPending = "signature_credential_reset_pending";
    public const string DeviceNotAllowed = "signature_device_not_allowed";
    public const string AttestationRequired = "identity_attestation_required";
    public const string TemplateRequired = "template_required";
    public const string PackNotActive = "pack_not_active";
    public const string AlreadyPending = "request_already_pending";
    public const string NotPending = "request_not_pending";
    public const string Expired = "request_expired";
    public const string SecondAdminRequired = "second_administrator_required";
    public const string SelfTarget = "credential_self_target";

    // events
    public const string ReqRequested = "identity.credentialreset.requested";
    public const string ReqApproved = "identity.credentialreset.approved";
    public const string ReqApplied = "identity.credentialreset.applied";
    public const string ReqRejected = "identity.credentialreset.rejected";
    public const string ReqWithdrawn = "identity.credentialreset.withdrawn";
    public const string ReqRefused = "identity.credentialreset.refused";
    public const string AssignmentRefused = "identity.roleassignment.refused";
    public const string AccessDenied = "security.access_denied";

    // kinds and keys
    public const string PasswordRecall = "password_recall";
    public const string SecondFactorReset = "second_factor_reset";
    public const string DeviceCheckKey = "regulated_records.signing_device_check";
    public const string RangesKey = "regulated_records.signing_ranges";
    public const string Method = "in_person_photo_id";
    public const string NewPassword = "Harbor-Lantern-Quay-2027!";

    // ------------------------------------------------------------------------------------------- worlds

    public sealed record P11(R9Calc.Ctx X, R2Pack.Person Dana, R2Pack.Person Marcus);

    /// <summary>
    /// A fresh organization: Dana and Marcus (pack_records verbs at South) signed in at 07:00, then (unless off) regulated_records switched on and
    /// both attested by administrator B (C8), test_pack_slotted_action set to Part 11; the clock at 08:00 of 2027-01-18.
    /// </summary>
    public static async Task<P11> Part11Async(TestDatabase fx, string key, bool rrOn = true, bool attest = true)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(7);
        var dana = await SignerAsync(fx, x, "Dana");
        var marcus = await SignerAsync(fx, x, "Marcus");
        if (rrOn) await R15.RrOnAsync(fx, x);
        if (rrOn && attest)
        {
            await AttestAsync(x.AdminB, dana.Id);
            await AttestAsync(x.AdminB, marcus.Id);
        }

        await R3Sig.Part11Async(x, Slotted);
        Now = Day16(8);
        return new P11(x, dana, marcus);
    }

    // ------------------------------------------------------------------------------------------- harness simulations (C7)

    /// <summary>The person's authenticator factor becomes a passkey factor: no active authenticator app remains.</summary>
    public static Task PasskeyOnlyAsync(TestDatabase fx, Guid user) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.mfa_factor SET kind = 'passkey', label = 'QA passkey' WHERE user_id = @u", ("u", user));

    public static Task MustChangeAsync(TestDatabase fx, Guid user, bool value = true) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.credential SET must_change = @v WHERE user_id = @u", ("v", value), ("u", user));

    public static Task<bool> MustChangeOfAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<bool>(c, "SELECT must_change FROM app.credential WHERE user_id = @u", ("u", user)));

    /// <summary>Failed-attempt rows (records or work orders) naming the person (actor or payload).</summary>
    public static Task<long> AttemptsAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action IN ('records.signature.attempt_failed', 'workorders.signature.attempt_failed')
            AND (actor_id = @u OR new_value::text LIKE '%' || @t || '%')
            """, ("u", user), ("t", user.ToString()));

    /// <summary>Rows of <paramref name="action"/> whose payload or reason carries <paramref name="text"/>.</summary>
    public static Task<long> RowsWithAsync(TestDatabase fx, Guid org, string action, string text) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND (coalesce(new_value::text, '') || ' ' || coalesce(reason, '')) LIKE '%' || @t || '%'",
            ("a", action), ("t", text));

    public static Task<long> RowsByActorKindAsync(TestDatabase fx, Guid org, string action, string actorKind) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_kind = @k", ("a", action), ("k", actorKind));

    public static Task<long> RowsAsync(TestDatabase fx, Guid org, string action) => fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", action));

    /// <summary>The person's live session ids.</summary>
    public static Task<long> LiveSessionsAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.session WHERE user_id = @u AND ended_at IS NULL", ("u", user));

    public static Task<long> ActiveFactorsAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.mfa_factor WHERE user_id = @u AND active", ("u", user));

    public static Task<long> NoticesLikeAsync(TestDatabase fx, Guid org, string prefix, Guid recipient) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code LIKE @p || '%' AND n.recipient_user_id = @u",
            ("p", prefix), ("u", recipient));

    // ------------------------------------------------------------------------------------------- identity attestations (Run 9 R3 routes)

    public static Task<HttpResponseMessage> AttestRawAsync(ApiClient admin, Guid user, string verifiedOn = "2027-01-11", string method = Method) =>
        R9Calc.OpPostAsync(admin, $"{V1}/users/{user}/identity-attestations", new { methodCode = method, verifiedOn, note = "Badge photo checked against a driving licence (QA)" });

    public static async Task<Guid> AttestAsync(ApiClient admin, Guid user, string verifiedOn = "2027-01-11") =>
        R9Calc.Id(await R9Calc.OkAsync(await AttestRawAsync(admin, user, verifiedOn), "record an identity attestation"));

    public static Task<HttpResponseMessage> RevokeAttestationAsync(ApiClient admin, Guid user, Guid attestation) =>
        R9Calc.OpPostAsync(admin, $"{V1}/users/{user}/identity-attestations/{attestation}/revoke", new { reason = "Identity document found expired (QA)" });

    // ------------------------------------------------------------------------------------------- roles and assignments

    public static Task<HttpResponseMessage> AssignRawAsync(ApiClient admin, Guid user, Guid role, Guid site) =>
        R9Calc.OpPostAsync(admin, $"{V1}/users/{user}/role-assignments", new { roleId = role, allSites = false, siteIds = new[] { site }, reason = "Signer for the plant quality program (QA)" });

    public static Task<long> AssignmentsAsync(TestDatabase fx, Guid org, Guid user, Guid role) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.role_assignment WHERE user_id = @u AND role_id = @r", ("u", user), ("r", role));

    /// <summary>A plain person (baseline Technician at South), not signed in.</summary>
    public static async Task<Guid> PlainUserAsync(TestDatabase fx, R9Calc.Ctx x, string who) =>
        await fx.CreateUserAsync(x.Org, $"{who} {Hex(4)}", $"{who.ToLowerInvariant()}.{Hex(8)}@{x.O.Org.Code}.test", BaselineRoles.Technician, [x.South]);

    /// <summary>A third administrator (all sites) signed in on the mutable host.</summary>
    public static async Task<(Guid Id, ApiClient Client)> ThirdAdminAsync(TestDatabase fx, R9Calc.Ctx x, string who = "Tariq")
    {
        var email = $"{who.ToLowerInvariant()}.{Hex(8)}@{x.O.Org.Code}.test";
        var id = await fx.CreateUserAsync(x.Org, $"{who} Admin {Hex(4)}", email, BaselineRoles.Administrator);
        var client = await R9Clk.SignInAsync(fx, x.O.Org.Code, email);
        // Run 15 R2 (disclosed amendment, F1645): the session is kept alive on the mutable clock like every other helper's (K1), so a later
        // Now (09:00) does not expire it before the race
        await R9Clk.KeepSessionsAsync(fx, x.Org);
        return (id, client);
    }

    /// <summary>Administrator A becomes the only active holder of users.administer: B and the Main Plant administrator are deactivated by the harness.</summary>
    public static async Task SoleAdminAsync(TestDatabase fx, R9Calc.Ctx x)
    {
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.app_user SET status = 'deactivated', deactivated_at = now(), deactivation_reason = 'QA sole administrator world'
            WHERE org_id = @o AND id <> @a AND id IN (
              SELECT ra.user_id FROM app.role_assignment ra JOIN app.role r ON r.id = ra.role_id WHERE r.org_id = @o AND r.baseline AND r.name = 'Administrator')
            """, ("o", x.Org), ("a", x.AdminAId));
        Assert.Equal(1L, await fx.CountAsync(x.Org, """
            SELECT count(DISTINCT u.id) FROM app.app_user u JOIN app.role_assignment ra ON ra.user_id = u.id JOIN app.role r ON r.id = ra.role_id
            WHERE u.status = 'active' AND r.baseline AND r.name = 'Administrator'
            """));
    }

    // ------------------------------------------------------------------------------------------- delegations (C6)

    /// <summary>The delegator (holding the approve verbs) delegates <paramref name="areas"/> to <paramref name="delegate"/> for 2027-01-18 to 2027-01-24.</summary>
    public static async Task<Guid> DelegateAsync(ApiClient delegator, Guid delegateId, Guid site, params string[] areas) =>
        R9Calc.Id(await R9Calc.OkAsync(await delegator.PostAsync(Delegations, new
        {
            delegatorId = (Guid?)null, delegateId, startsOn = "2027-01-18", endsOn = "2027-01-24", areas = areas.Length == 0 ? ["pack_records"] : areas, allSites = false,
            siteIds = new[] { site }, reason = "Annual leave (QA)",
        }), "create the delegation"));

    /// <summary>
    /// C7: a real badge session on the mutable host. The person is an operator-and-driver user holding only the baseline Operator and Driver
    /// role (badge eligibility), and the harness widens that role in this organization with pack_records view, create and sign (the AC4 "custom
    /// grant" case: a badge MFA exemption must never carry a Part 11 signature). The person has a password and no authenticator.
    /// </summary>
    public static async Task<R2Pack.Person> BadgeSignerAsync(TestDatabase fx, R9Calc.Ctx x, string who)
    {
        var role = await fx.RoleIdAsync(x.Org, BaselineRoles.OperatorDriver);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.role_permission (org_id, id, role_id, permission_id, effective_from, granted_by, created_by, updated_by)
            SELECT @o, uuidv7(), @r, p.id, '2020-01-01T00:00:00Z', @a, @a, @a FROM platform.permission p
            WHERE p.area = 'pack_records' AND p.action IN ('view', 'create', 'sign')
              AND NOT EXISTS (SELECT 1 FROM app.role_permission rp WHERE rp.role_id = @r AND rp.permission_id = p.id AND rp.effective_to IS NULL)
            """, ("o", x.Org), ("r", role), ("a", x.AdminAId));
        var email = $"{who.ToLowerInvariant()}.{Hex(8)}@{x.O.Org.Code}.test";
        var name = $"{who} {Hex(4)}";
        var id = await fx.OperatorAsync(x.Org, name, email);
        await fx.PasswordAsync(x.Org, id); // a password exists, so the SSO-only rule (K522) never decides the badge case
        var code = await R5Labels.IssueBadgeAsync(x.AdminA, id);
        var client = new ApiClient(Host(fx));
        var res = await client.PostAsync($"{V1}/auth/badge/sign-in", new { organization = x.O.Org.Code, code, pin = "2580", deviceId = "qa-st-2" });
        Assert.True(res.IsSuccessStatusCode && client.HasSession, $"badge sign-in: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        await KeepSessionsAsync(fx, x.Org);
        return new R2Pack.Person(id, email, name, client, [], 0);
    }

    // ------------------------------------------------------------------------------------------- credential requests (C2)

    public static Task<HttpResponseMessage> RequestAsync(ApiClient admin, Guid target, string kind, string? reason = "Phone with the authenticator was lost on site (QA)", string? op = null) =>
        R9Calc.OpPostAsync(admin, CredReq, new { targetUserId = target, kind, reason }, op);

    public static async Task<JsonObject> RequestOkAsync(ApiClient admin, Guid target, string kind, string what = "credential request") =>
        await R9Calc.OkAsync(await RequestAsync(admin, target, kind), what);

    public static Task<HttpResponseMessage> ApproveReqAsync(ApiClient admin, Guid id, string? op = null) => R9Calc.OpPostAsync(admin, $"{CredReq}/{id}/approve", new { }, op);

    public static Task<HttpResponseMessage> RejectReqAsync(ApiClient admin, Guid id, string? reason = "Not confirmed with the person (QA)") =>
        R9Calc.OpPostAsync(admin, $"{CredReq}/{id}/reject", new { reason });

    public static Task<HttpResponseMessage> WithdrawReqAsync(ApiClient admin, Guid id, string? reason = "Phone found again (QA)") =>
        R9Calc.OpPostAsync(admin, $"{CredReq}/{id}/withdraw", new { reason });

    public static Task<JsonObject> ReqRowAsync(TestDatabase fx, Guid org, Guid id) => R15.RowAsync(fx, org, "credential_reset_request", id);

    public static Task<long> ReqRowsAsync(TestDatabase fx, Guid org, Guid target, string? status = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.credential_reset_request WHERE target_user_id = @t AND (@s::text IS NULL OR status = @s::text)", ("t", target), ("s", status));

    /// <summary>The audit rows of <paramref name="action"/> about the request (entity id or payload).</summary>
    public static Task<long> ReqAuditAsync(TestDatabase fx, Guid org, string action, Guid request) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND (entity_id = @r OR new_value::text LIKE '%' || @t || '%')", ("a", action), ("r", request), ("t", request.ToString()));

    /// <summary>
    /// A request row inserted by the harness (owner context, triggers on): pending, for <paramref name="target"/>, requested by
    /// <paramref name="by"/>; the isolation tests do not depend on the route.
    /// </summary>
    public static async Task<Guid> InsertRequestAsync(TestDatabase fx, Guid org, Guid target, Guid by, string kind = SecondFactorReset)
    {
        var id = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO app.credential_reset_request (org_id, id, target_user_id, kind, reason, requested_by, target_is_signer, expires_at, created_by, updated_by)
            VALUES (@o, @i, @t, @k, 'Phone with the authenticator was lost on site (QA)', @b, true, now() + interval '72 hours', @b, @b)
            """, ("o", org), ("i", id), ("t", target), ("k", kind), ("b", by));
        return id;
    }

    // ------------------------------------------------------------------------------------------- sign-in (C3)

    public static Task<HttpResponseMessage> SignInRawAsync(ApiClient c, R9Calc.Ctx x, string email, string password) =>
        c.PostAsync($"{V1}/auth/sign-in", new { organization = x.O.Org.Code, email, password });

    // ------------------------------------------------------------------------------------------- regulated_records settings (C4)

    public static Task<HttpResponseMessage> DraftSettingAsync(ApiClient c, string key, Guid? site, object? value, string effectiveFrom = "2027-01-18", string? reason = "Plant network only for Part 11 signing (QA)") =>
        c.PutAsync($"{RrSettings}/{key}", new Dictionary<string, object?> { ["siteId"] = site, ["value"] = value, ["reason"] = reason, ["effectiveFrom"] = effectiveFrom });

    public static Task<HttpResponseMessage> ApproveSettingAsync(ApiClient c, Guid id) => R9Calc.OpPostAsync(c, $"{RrSettings}/{id}/approve", new { });

    /// <summary>Administrator A drafts, administrator B approves.</summary>
    public static async Task<Guid> SettingAsync(R9Calc.Ctx x, string key, Guid? site, object value, string effectiveFrom = "2027-01-18")
    {
        var id = R9Calc.Id(await R9Calc.OkAsync(await DraftSettingAsync(x.AdminA, key, site, value, effectiveFrom), $"draft {key}"));
        await R9Calc.OkAsync(await ApproveSettingAsync(x.AdminB, id), $"approve {key}");
        return id;
    }

    // ------------------------------------------------------------------------------------------- a host that takes the client address (REC-30)

    private sealed class MutableClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _ipHost;

    /// <summary>The mutable-clock host that also takes the client address from <see cref="R6.RemoteIpHeader"/> (the R6 technique).</summary>
    public static WebApplicationFactory<Program> IpHost(TestDatabase fx)
    {
        lock (HostGate)
        {
            _ = fx.Api;
            return _ipHost ??= fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            {
                s.AddSingleton<IClock>(new MutableClock());
                s.AddSingleton<IStartupFilter, RemoteIp>();
            }));
        }
    }

    private sealed class RemoteIp : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(R6.RemoteIpHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    /// <summary>A person holding the pack_records verbs at South, signed in (with enrolment) on <see cref="IpHost"/> from <paramref name="ip"/>.</summary>
    public static async Task<R2Pack.Person> IpSignerAsync(TestDatabase fx, R9Calc.Ctx x, string who, string ip)
    {
        var role = await RoleAsync(x);
        var email = $"{who.ToLowerInvariant()}.{Hex(8)}@{x.O.Org.Code}.test";
        var name = $"{who} {Hex(4)}";
        var id = await fx.CreateUserWithRoleAsync(x.Org, name, email, role, [x.South]);
        var client = new ApiClient(IpHost(fx));
        client.Headers[R6.RemoteIpHeader] = ip;
        var json = await ApiClient.JsonAsync(await client.PostAsync($"{V1}/auth/sign-in", new { organization = x.O.Org.Code, email, password = fx.Password }));
        Assert.True((string?)json["status"] == "mfa_enrolment_required", "sign-in asks for enrolment: " + json.ToJsonString());
        var ticket = (string)json["ticket"]!;
        var start = await ApiClient.JsonAsync(await client.PostAsync($"{V1}/auth/mfa/enrol/start", new { ticket }));
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var step = Totp.StepAt(Now);
        var res = await client.PostAsync($"{V1}/auth/mfa/enrol/confirm", new { ticket, enrolmentId = (string)start["enrolmentId"]!, code = Totp.Code(secret, step) });
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"enrol/confirm {email}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        await KeepSessionsAsync(fx, x.Org);
        return new R2Pack.Person(id, email, name, client, secret, step);
    }

    // ------------------------------------------------------------------------------------------- the R2 slots fixture pack (REC-22, REC-27, REC-29)

    /// <summary>
    /// A fresh fixture pack (__PACK__ = a new code) with three record types: __PACK___meaning (slot 1 reviewed, slot 2 decided, slot_templates
    /// {1: __PACK___reviewer, 2: __PACK___approver}, slot 2 earlier_signer), __PACK___sod (slot 2 earlier_signer and record_creator,
    /// allow_override false) and __PACK___seq (slots 1 and 3 required, slot 2 optional), and the two role templates (per site, pack_records view
    /// and sign). Today the loader ignores slot_templates (an unknown layout key), so the file loads; R2 validates it (spec 3.4).
    /// </summary>
    public const string SlotsFixture = """
        {
          "pack": { "code": "__PACK__", "name": "QA R15 R2 signing authority (__PACK__)", "version": "1.0.0", "umbrella": "safety" },
          "content": {
            "version": "1", "citation": "starter structure", "effectiveFrom": "2027-01-01", "releasedOn": "2027-01-01",
            "summary": "QA integration fixture: per-meaning signing authority, separation of duties and slot order",
            "signature_meanings": [ { "code": "decided", "label": "Decided" }, { "code": "reviewed", "label": "Reviewed" } ],
            "record_types": [
              { "code": "__PACK___meaning", "name": "Per-meaning record (QA __PACK__)", "module": "records", "table": "app.pack_record", "event": "closed",
                "purge": false, "regulated": false, "pack_code": "__PACK__", "signature_level": "simple",
                "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ], "retention": "none stated" },
              { "code": "__PACK___sod", "name": "Separation record (QA __PACK__)", "module": "records", "table": "app.pack_record", "event": "closed",
                "purge": false, "regulated": false, "pack_code": "__PACK__", "signature_level": "simple",
                "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ], "retention": "none stated" },
              { "code": "__PACK___seq", "name": "Sequence record (QA __PACK__)", "module": "records", "table": "app.pack_record", "event": "closed",
                "purge": false, "regulated": false, "pack_code": "__PACK__", "signature_level": "simple",
                "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ], "retention": "none stated" }
            ],
            "record_layouts": [
              { "record_type_code": "__PACK___meaning", "layout_version": 1, "citation": "none stated",
                "fields": [ { "code": "note", "label": "Note", "kind": "text", "required": true, "max_length": 200 } ],
                "statuses": [ { "code": "open", "label": "Open", "closing": false, "requires_verb": null }, { "code": "closed", "label": "Closed", "closing": true, "requires_verb": null } ],
                "slot_templates": { "1": [ "__PACK___reviewer" ], "2": [ "__PACK___approver" ] } },
              { "record_type_code": "__PACK___sod", "layout_version": 1, "citation": "none stated",
                "fields": [ { "code": "note", "label": "Note", "kind": "text", "required": true, "max_length": 200 } ],
                "statuses": [ { "code": "open", "label": "Open", "closing": false, "requires_verb": null }, { "code": "closed", "label": "Closed", "closing": true, "requires_verb": null } ] },
              { "record_type_code": "__PACK___seq", "layout_version": 1, "citation": "none stated",
                "fields": [ { "code": "note", "label": "Note", "kind": "text", "required": true, "max_length": 200 } ],
                "statuses": [ { "code": "open", "label": "Open", "closing": false, "requires_verb": null }, { "code": "closed", "label": "Closed", "closing": true, "requires_verb": null } ] }
            ],
            "role_templates": [
              { "code": "__PACK___reviewer", "label": "E-record reviewer (QA)", "family": "safety", "per_site": true, "citation": "none stated",
                "grants": [ { "area": "pack_records", "verb": "view" }, { "area": "pack_records", "verb": "sign" } ] },
              { "code": "__PACK___approver", "label": "E-record approver (QA)", "family": "safety", "per_site": true, "citation": "none stated",
                "grants": [ { "area": "pack_records", "verb": "view" }, { "area": "pack_records", "verb": "sign" } ] }
            ],
            "signature_slot_rules": [
              { "record_type": "__PACK___meaning", "slot_no": 1, "label": "Review", "meaning": "reviewed", "signer_role": "verifier", "required": true, "signer_mode": "single", "excluded_sets": [] },
              { "record_type": "__PACK___meaning", "slot_no": 2, "label": "Approval", "meaning": "decided", "signer_role": "approver", "required": true, "signer_mode": "single", "excluded_sets": [ "earlier_signer" ] },
              { "record_type": "__PACK___sod", "slot_no": 1, "label": "Author", "meaning": "reviewed", "signer_role": "completer", "required": true, "signer_mode": "single", "excluded_sets": [] },
              { "record_type": "__PACK___sod", "slot_no": 2, "label": "Approval", "meaning": "decided", "signer_role": "approver", "required": true, "signer_mode": "single",
                "excluded_sets": [ "earlier_signer", "record_creator" ], "allow_override": false },
              { "record_type": "__PACK___seq", "slot_no": 1, "label": "Author", "meaning": "reviewed", "signer_role": "completer", "required": true, "signer_mode": "single", "excluded_sets": [] },
              { "record_type": "__PACK___seq", "slot_no": 2, "label": "Optional review", "meaning": "reviewed", "signer_role": "verifier", "required": false, "signer_mode": "single", "excluded_sets": [] },
              { "record_type": "__PACK___seq", "slot_no": 3, "label": "Approval", "meaning": "decided", "signer_role": "approver", "required": true, "signer_mode": "single", "excluded_sets": [] }
            ]
          }
        }
        """;

    public sealed record Slots(string Pack, Guid PackId)
    {
        public string Meaning => Pack + "_meaning";

        public string Sod => Pack + "_sod";

        public string Seq => Pack + "_seq";

        public string Reviewer => Pack + "_reviewer";

        public string Approver => Pack + "_approver";
    }

    /// <summary>The slots fixture loaded under a new code and switched on for the organization (at <see cref="R9Clk.Now"/>).</summary>
    public static async Task<Slots> SlotsPackAsync(TestDatabase fx, R9Calc.Ctx x)
    {
        var pack = "qa15" + Hex(8);
        var dir = R12Pack.NewFolder("r15r2-slots");
        await File.WriteAllBytesAsync(Path.Combine(dir, pack + ".pack.json"), new UTF8Encoding(false).GetBytes(R12Pack.Fill(SlotsFixture, pack)));
        var report = await R12Pack.Loader().LoadFolderAsync(dir);
        Assert.All(report.Files, f => Assert.True(f.Outcome == PackFileOutcome.Loaded, "the R2 slots fixture loads: " + R12Pack.Show(f)));
        var id = await R12Pack.PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, id, "on", null, "QA signing authority programme starts"), "slots fixture on (organization)");
        return new Slots(pack, id);
    }

    public static async Task<Guid> SlotRecordAsync(ApiClient c, R9Calc.Ctx x, string type, string title, Guid? site = null) =>
        R9Calc.Id(await R2Pack.CreateOkAsync(c, R2Pack.RecordBody(type, site ?? x.South, title, new() { ["note"] = "Batch record review (QA)" }), $"create {title}"));

    /// <summary>The template given to the person at the site by administrator A (role template instance).</summary>
    public static async Task TemplateAsync(R9Calc.Ctx x, string template, Guid user, Guid site) =>
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(x.AdminA, template, user, site, "Named by the quality manager (QA)"), $"assign {template}");

    public static JsonObject SlotOf(JsonObject[] slots, int no)
    {
        var s = slots.SingleOrDefault(r => (int?)r["slotNo"] == no);
        Assert.True(s is not null, $"slot {no} is listed: {string.Join(", ", slots.Select(r => r.ToJsonString()))}");
        return s!;
    }

    public static bool? MaySign(JsonObject slot) => slot["callerMaySign"] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
}
