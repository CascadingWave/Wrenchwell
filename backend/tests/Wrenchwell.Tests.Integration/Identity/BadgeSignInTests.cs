using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// PLT-53 operator and driver role (badge QR plus PIN), fn-idn-badge-token: issue, revoke and PIN reset by an
/// administrator; sign-in by badge and PIN (exempt from MFA by design, trigger spec section 4); lockout, idle timeout,
/// opaque token, minimal permissions, MFA exemption scope and organization isolation.
/// </summary>
public sealed class BadgeSignInTests(TestDatabase fx)
{
    private async Task<(ApprovalOrg Org, ApiClient Admin, Guid Operator, string Code)> SetupAsync(string key, string pin = "2580")
    {
        var o = await R2.OrgAsync(fx, key);
        var admin = await fx.AdminAsync(o);
        var op = await fx.OperatorAsync(o.Org.OrgId, "Dana Driver", $"dana@{o.Org.Code}.test");
        var code = await R5Labels.IssueBadgeAsync(admin, op, pin);
        return (o, admin, op, code);
    }

    [Fact] // PLT-53 AC1: badge plus PIN signs the operator in (no MFA), a shared-device session with only inspect and report permissions; issue and sign-in audited
    public async Task PLT53_AC1_GivenOperatorWithBadge_WhenScanAndPin_ThenSignedInWithInspectAndReportOnly()
    {
        var (o, admin, op, code) = await SetupAsync("badge-ac1");
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'badge.issued' AND new_value->>'user_id' = @u", ("u", op.ToString())));
        var view = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{op}/badge"));
        Assert.Equal(("issued", true), ((string)view["status"]!, (bool)view["pinSet"]!));

        // step 1: scan (the QR payload carries the prefix) -> PIN required; step 2: PIN -> signed in
        var probe = new ApiClient(fx.Api);
        var check = await R2.OkJsonAsync(await probe.PostAsync("/api/v1/auth/badge/check", new { organization = o.Org.Code, code = "WWB:" + code.Replace("-", string.Empty), deviceId = "qa-tablet-1" }));
        Assert.Equal("pin_required", (string)check["status"]!);
        var (client, res) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, code, "2580");
        var body = await R2.OkJsonAsync(res);
        Assert.Equal(("signed_in", "Dana Driver"), ((string)body["status"]!, (string)body["userName"]!));
        Assert.True(client.HasSession);

        var me = await R2.OkJsonAsync(await client.GetAsync("/api/v1/auth/me"));
        // Run 4 R5 disclosed edit (Q4/K81, RS): the Operator gains exactly checklists.execute for the pre-use check (PMS-23); nothing else changes
        Assert.Equal(["assets.view", "checklists.execute", "comments.view", "meters.create", "meters.view", "requests.create", "requests.view"], me["permissions"]!.AsArray().Select(p => (string)p!).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.session WHERE user_id = @u AND kind = 'shared_device' AND ended_at IS NULL AND device_id_claimed = 'qa-tablet-1'", ("u", op)));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.badge_sign_in' AND actor_id = @u", ("u", op)));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.mfa_factor WHERE user_id = @u", ("u", op)));

        // the badge session can scan (assets.view)
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await client.GetAsync("/api/v1/scan/resolve?code=NOPE-1"));
    }

    [Fact] // PLT-53 AC2: five wrong PINs lock the badge, write the lockout audit event and notify the supervisors; the right PIN is then refused until reset
    public async Task PLT53_AC2_GivenFiveWrongPins_WhenSubmitted_ThenLockedAuditedAndSupervisorNotified()
    {
        var (o, admin, op, code) = await SetupAsync("badge-ac2");
        var threshold = (int)await fx.CountAsync(o.Org.OrgId, "SELECT lockout_threshold::bigint FROM app.tenant_configuration");
        for (var i = 1; i < threshold; i++)
        {
            var (_, wrong) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, code, "9753");
            var w = await R4Assets.ProblemAsync(wrong, HttpStatusCode.Unauthorized);
            Assert.Equal((i, threshold), ((int)w["attemptsUsed"]!, (int)w["attemptsAllowed"]!));
        }

        var (_, last) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, code, "9753");
        await R2.AssertStatusAsync((HttpStatusCode)423, last);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.lockout' AND entity_type = 'badge_token'"));
        Assert.Equal((long)threshold, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.sign_in_failed' AND new_value->>'reason' = 'wrong_pin'"));
        var alerts = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = 'account_locked' AND n.recipient_user_id = ANY(@admins) AND n.subject_record_id = @op
            """, ("admins", new[] { o.Org.AdminId, o.Admin2Id }), ("op", op)));
        Assert.Equal(2L, alerts);

        // the right PIN (from another device) is refused while locked; a PIN reset by an administrator unlocks it
        var (_, locked) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, code, "2580", "qa-tablet-2");
        await R2.AssertStatusAsync((HttpStatusCode)423, locked);
        Assert.Equal("locked", (string)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{op}/badge")))["status"]!);
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{op}/badge/pin", new { pin = "1357", reason = "Unlocked after check" }));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'badge.pin_reset' AND new_value->>'unlocked' = 'true'"));
        var (_, ok) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, code, "1357", "qa-tablet-2");
        await R2.OkJsonAsync(ok);

        // per-device rate limit: the first device, which made the failed attempts, is refused for a while
        var (_, limited) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, code, "1357");
        await R2.AssertStatusAsync((HttpStatusCode)429, limited);
    }

    [Fact] // PLT-53 AC3: a badge session idle past the short timeout ends; the PIN is required again and works
    public async Task PLT53_AC3_GivenIdleBadgeSession_WhenTouched_ThenPinRequiredAgain()
    {
        var (o, _, op, code) = await SetupAsync("badge-ac3");
        var (client, res) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, code, "2580");
        await R2.OkJsonAsync(res);
        // the badge idle timeout is the short rule value, not the organization's staff value
        var idleMinutes = await fx.CountAsync(o.Org.OrgId,
            "SELECT round(extract(epoch FROM idle_expires_at - started_at) / 60)::bigint FROM app.session WHERE user_id = @u AND ended_at IS NULL", ("u", op));
        var staffIdle = await fx.CountAsync(o.Org.OrgId, "SELECT session_idle_minutes::bigint FROM app.tenant_configuration");
        Assert.True(idleMinutes < staffIdle, $"badge idle {idleMinutes} min should be shorter than the staff idle {staffIdle} min");

        await fx.SuperExecAsync("UPDATE app.session SET started_at = now() - interval '20 minutes', last_activity_at = now() - interval '10 minutes', idle_expires_at = now() - interval '1 minute', row_version = row_version + 1 WHERE user_id = @u",
            ("u", op));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await client.GetAsync("/api/v1/auth/me"));
        var (again, res2) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, code, "2580");
        await R2.OkJsonAsync(res2);
        await R2.OkJsonAsync(await again.GetAsync("/api/v1/auth/me"));
    }

    [Fact] // PLT-53 AC4: a revoked badge is refused at once (scan step and sign-in) with the generic message; its open sessions end; the revoke is audited
    public async Task PLT53_AC4_GivenRevokedBadge_WhenScanned_ThenRefusedAtOnce()
    {
        var (o, admin, op, code) = await SetupAsync("badge-ac4");
        var (client, res) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, code, "2580");
        await R2.OkJsonAsync(res);
        await R4Assets.ProblemAsync(await admin.PostAsync($"/api/v1/users/{op}/badge/revoke", new { reason = "" }), (HttpStatusCode)422);
        var view = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{op}/badge/revoke", new { reason = "Badge lost" }));
        Assert.Equal("revoked", (string)view["status"]!);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'badge.revoked' AND reason = 'Badge lost'"));

        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await client.GetAsync("/api/v1/auth/me"));
        var probe = new ApiClient(fx.Api);
        var check = await R4Assets.ProblemAsync(await probe.PostAsync("/api/v1/auth/badge/check", new { organization = o.Org.Code, code, deviceId = "qa-tablet-9" }), HttpStatusCode.Unauthorized);
        Assert.Equal("We could not sign you in with that badge.", (string)check["detail"]!);
        var (_, refused) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, code, "2580", "qa-tablet-9");
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, refused);
    }

    [Fact] // PLT-53 AC5: the QR payload carries no user identifier; a bare user id (or a random string) presented as a token is refused like an unknown badge
    public async Task PLT53_AC5_GivenBareUserId_WhenPresentedAsToken_ThenRefused()
    {
        var o = await R2.OrgAsync(fx, "badge-ac5");
        var admin = await fx.AdminAsync(o);
        var op = await fx.OperatorAsync(o.Org.OrgId, "Opaque Operator", "opaque@badge-ac5.test");
        var issued = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{op}/badge", new { pin = "2580" }));
        var payload = (string)issued["qrPayload"]!;
        Assert.DoesNotContain(op.ToString("N"), payload.ToLowerInvariant(), StringComparison.Ordinal);
        Assert.DoesNotContain(op.ToString(), payload.ToLowerInvariant(), StringComparison.Ordinal);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE new_value::text LIKE '%' || @c || '%'",
            ("c", ((string)issued["code"]!).Replace("-", string.Empty)))); // the code is never written to the audit trail

        foreach (var token in new[] { op.ToString(), op.ToString("N"), "WWB:" + op.ToString("N") })
        {
            var (_, res) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, token, "2580", "qa-ac5-" + token.Length);
            await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, res);
        }
    }

    [Fact] // PLT-53 AC6: a badge session gets 403 from admin, export, role and unrelated work endpoints; widening the role ends the badge session and blocks badge sign-in
    public async Task PLT53_AC6_GivenOperatorSession_WhenCallingAdminExportRoleEndpoints_Then403()
    {
        var (o, admin, op, code) = await SetupAsync("badge-ac6");
        var (client, res) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, code, "2580");
        await R2.OkJsonAsync(res);
        var calls = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Get, "/api/v1/users", null),
            (HttpMethod.Get, "/api/v1/roles", null),
            (HttpMethod.Post, "/api/v1/roles", new { name = "Wider", permissions = new[] { "users.administer" } }),
            (HttpMethod.Post, $"/api/v1/users/{op}/role-assignments", new { roleId = Guid.NewGuid(), allSites = true, reason = "self" }),
            (HttpMethod.Post, "/api/v1/exports", new { kind = "single_record", entityType = "app_user", entityId = op, formats = new[] { "readable" } }),
            (HttpMethod.Get, "/api/v1/settings", null),
            (HttpMethod.Post, "/api/v1/assets", new { name = "x" }),
            (HttpMethod.Post, "/api/v1/labels/print", new { selection = new { assetIds = new[] { Guid.NewGuid() } }, formatId = Guid.NewGuid() }),
            (HttpMethod.Get, "/api/v1/transfers", null),
        };
        foreach (var (method, path, body) in calls)
        {
            var r = await client.SendAsync(method, path, body);
            Assert.True(r.StatusCode == HttpStatusCode.Forbidden, $"{method} {path}: expected 403, got {(int)r.StatusCode}");
        }

        // an administrator adds another role: the badge session ends and badge sign-in is refused (no widened badge session)
        var tech = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Technician);
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{op}/role-assignments", new { roleId = tech, allSites = true, siteIds = Array.Empty<Guid>(), reason = "Also a technician" }));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await client.GetAsync("/api/v1/auth/me"));
        var (_, refused) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, code, "2580");
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, refused);
    }

    [Fact] // PLT-53 AC7: weak PINs are refused at issue and reset; a badge is only for an operator/driver holding only that role
    public async Task PLT53_AC7_GivenWeakPinOrIneligibleUser_WhenIssuing_ThenRefused()
    {
        var o = await R2.OrgAsync(fx, "badge-ac7");
        var admin = await fx.AdminAsync(o);
        var op = await fx.OperatorAsync(o.Org.OrgId, "Pin Operator", "pin@badge-ac7.test");
        foreach (var pin in new[] { "1234", "1111", "4321", "12", "12345678", "12a4", "" })
        {
            var r = await R4Assets.ProblemAsync(await admin.PostAsync($"/api/v1/users/{op}/badge", new { pin }), (HttpStatusCode)422);
            Assert.NotNull(r["errors"]!["pin"]);
        }

        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.badge_token WHERE user_id = @u", ("u", op)));
        await R5Labels.IssueBadgeAsync(admin, op, "2580");
        await R4Assets.ProblemAsync(await admin.PostAsync($"/api/v1/users/{op}/badge/pin", new { pin = "0000" }), (HttpStatusCode)422);

        // a technician (not an operator/driver) cannot hold a badge
        var notOp = await R4Assets.ProblemAsync(await admin.PostAsync($"/api/v1/users/{o.Org.TechId}/badge", new { pin = "2580" }), (HttpStatusCode)422);
        Assert.NotNull(notOp["errors"]!["user"]);
        Assert.Equal("none", (string)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{o.Org.TechId}/badge")))["status"]!);

        // a reissue replaces the old badge: the old code stops working
        var first = await R5Labels.IssueBadgeAsync(admin, op, "2580");
        var second = await R5Labels.IssueBadgeAsync(admin, op, "2580");
        var (_, old) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, first, "2580", "qa-ac7-a");
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, old);
        var (_, current) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, second, "2580", "qa-ac7-b");
        await R2.OkJsonAsync(current);

        // a technician cannot administer badges (users.administer)
        var techClient = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await techClient.PostAsync($"/api/v1/users/{op}/badge", new { pin = "2580" }));
    }

    [Fact] // PLT-53 AC8: the MFA exemption is the badge path only: an operator signing in with a password is asked for MFA like an office user
    public async Task PLT53_AC8_GivenOperatorWithPassword_WhenPasswordSignIn_ThenMfaRequired()
    {
        var o = await R2.OrgAsync(fx, "badge-ac8");
        var op = await fx.OperatorAsync(o.Org.OrgId, "Password Operator", "pw.operator@badge-ac8.test");
        await fx.PasswordAsync(o.Org.OrgId, op);
        var client = new ApiClient(fx.Api);
        var res = await client.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email = "pw.operator@badge-ac8.test", password = fx.Password });
        var body = await R2.OkJsonAsync(res);
        Assert.Equal("mfa_enrolment_required", (string)body["status"]!);
        Assert.False(client.HasSession);
        // control: the office user (technician) is asked too
        var office = new ApiClient(fx.Api);
        var res2 = await office.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email = o.Org.TechEmail, password = fx.Password });
        Assert.Contains((string)(await R2.OkJsonAsync(res2))["status"]!, new[] { "mfa_enrolment_required", "mfa_required" });
    }

    [Fact] // PLT-53 AC10: a badge of organization B scanned at A is refused with the generic message, identical to an unknown badge; nothing of B is returned or written
    public async Task PLT53_AC10_GivenOrgBBadge_WhenScannedAtA_ThenGenericRefusal()
    {
        var a = await R2.OrgAsync(fx, "badge-ac10-a");
        var (b, _, opB, codeB) = await SetupAsync("badge-ac10-b");
        var unknown = "ABCDE-FGHJK-MNPQR-STVWX";
        var probe = new ApiClient(fx.Api);
        var cross = await probe.PostAsync("/api/v1/auth/badge/check", new { organization = a.Org.Code, code = codeB, deviceId = "qa-ac10" });
        var never = await probe.PostAsync("/api/v1/auth/badge/check", new { organization = a.Org.Code, code = unknown, deviceId = "qa-ac10" });
        Assert.Equal(HttpStatusCode.Unauthorized, cross.StatusCode);
        Assert.Equal(await never.Content.ReadAsStringAsync(), await cross.Content.ReadAsStringAsync());
        var (_, signIn) = await R5Labels.BadgeSignInAsync(fx, a.Org.Code, codeB, "2580", "qa-ac10-2");
        var (_, signNever) = await R5Labels.BadgeSignInAsync(fx, a.Org.Code, unknown, "2580", "qa-ac10-3");
        Assert.Equal(HttpStatusCode.Unauthorized, signIn.StatusCode);
        var body = await signIn.Content.ReadAsStringAsync();
        Assert.Equal(await signNever.Content.ReadAsStringAsync(), body);
        Assert.DoesNotContain("Dana", body, StringComparison.Ordinal);
        // nothing changed on B's badge; control: B's own organization accepts it
        Assert.Equal(0L, await fx.CountAsync(b.Org.OrgId, "SELECT failed_pin_attempts::bigint FROM app.badge_token WHERE user_id = @u", ("u", opB)));
        var (_, home) = await R5Labels.BadgeSignInAsync(fx, b.Org.Code, codeB, "2580", "qa-ac10-4");
        await R2.OkJsonAsync(home);
    }
}
