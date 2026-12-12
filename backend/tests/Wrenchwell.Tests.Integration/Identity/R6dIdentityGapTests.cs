using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using AssetEdits = Wrenchwell.Tests.Integration.Assets.AssetRecordTests;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// Round R6d (QA): acceptance scenarios of PLT-13 (second factor, recovery codes, password policy), PLT-15 (users: no
/// delete, deactivation effects, logging, email reuse, other organization) and PLT-16 (permissions per action and site,
/// custom roles, no self-grant, last administrator, baseline roles, other organization's role) that had no named test.
/// Each test uses its own throwaway organization.
/// </summary>
public sealed class R6dIdentityGapTests(TestDatabase fx)
{
    private const string GenericFailure = "We could not sign you in with those details. Check them and try again.";

    private sealed record Enrolled(ApiClient Client, byte[] Secret, string[] RecoveryCodes, string Ticket, string EnrolmentId);

    private static string Short() => Guid.NewGuid().ToString("N")[..6];

    private async Task<(Guid Id, string Email)> NewUserAsync(ApprovalOrg o, string name, string role, IReadOnlyList<Guid>? sites = null)
    {
        var email = $"{name.Replace(' ', '.').ToLowerInvariant()}.{Guid.NewGuid():N}"[..36] + $"@{o.Org.Code}.test";
        return (await fx.CreateUserAsync(o.Org.OrgId, name, email, role, sites), email);
    }

    /// <summary>The password step of sign-in from a fresh browser; returns the client and the step's status and ticket.</summary>
    private async Task<(ApiClient Client, string Status, string Ticket)> PasswordStepAsync(ApprovalOrg o, string email, string? password = null)
    {
        var c = new ApiClient(fx.Api);
        var body = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = password ?? fx.Password }));
        return (c, (string)body["status"]!, (string)body["ticket"]!);
    }

    /// <summary>Waits when the current 30-second step is about to roll over, so a code computed now is checked in the same step.</summary>
    private static async Task AwayFromStepEdgeAsync()
    {
        var stepMs = Totp.StepSeconds * 1000L;
        var into = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % stepMs;
        if (into > stepMs - 4000) await Task.Delay(TimeSpan.FromMilliseconds(stepMs - into + 500));
    }

    private static long StepNow() => Totp.StepAt(DateTimeOffset.UtcNow);

    /// <summary>First sign-in with authenticator enrolment (like ApiClient.SignInWithEnrolmentAsync) keeping the secret and the recovery codes shown.</summary>
    private async Task<Enrolled> EnrolAsync(ApprovalOrg o, string email)
    {
        var (c, status, ticket) = await PasswordStepAsync(o, email);
        Assert.Equal("mfa_enrolment_required", status);
        var start = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket }));
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var enrolmentId = (string)start["enrolmentId"]!;
        await AwayFromStepEdgeAsync();
        var confirm = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/mfa/enrol/confirm", new { ticket, enrolmentId, code = Totp.Code(secret, StepNow()) }));
        Assert.True((bool)confirm["signedIn"]!);
        Assert.True(c.HasSession);
        var codes = confirm["recoveryCodes"]!.AsArray().Select(x => (string)x!).ToArray();
        return new Enrolled(c, secret, codes, ticket, enrolmentId);
    }

    private Task<long> DeniedAsync(Guid org, Guid actor, string method, string path) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied' AND actor_id = @u AND new_value ->> 'method' = @m AND new_value ->> 'path' = @p",
            ("u", actor), ("m", method), ("p", path));

    private static async Task<int> RowVersionAsync(ApiClient admin, Guid user) => (int)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{user}")))["rowVersion"]!;

    private static async Task DeactivateAsync(ApiClient admin, Guid user, string reason = "Left the company") =>
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.PostAsync($"/api/v1/users/{user}/deactivate", new { reason, rowVersion = await RowVersionAsync(admin, user) }));

    private static async Task<JsonObject> WithoutTraceAsync(HttpResponseMessage res)
    {
        var body = await ApiClient.JsonAsync(res);
        body.Remove("traceId");
        return body;
    }

    private static async Task<Guid> CustomRoleAsync(ApiClient admin, string name, params string[] permissions) =>
        Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/roles",
            new { name, description = "QA custom role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null })))["id"]!);

    // ---------------------------------------------------------------- PLT-13 second factor and password policy

    [Fact] // PLT-13 AC1: enrolment activates the factor and shows a batch of single-use recovery codes once; they are stored only as hashes and are never shown again
    public async Task PLT13_AC1_GivenNewUser_WhenEnrollingAuthenticator_ThenFactorActiveAndRecoveryCodesShownOnceAndStoredHashed()
    {
        var o = await R2.OrgAsync(fx, "r6d-mfa");
        var admin = await fx.AdminAsync(o);
        var (user, email) = await NewUserAsync(o, "Rhea Recovery", BaselineRoles.Technician);
        var e = await EnrolAsync(o, email);

        // a batch of distinct codes, one stored row per code
        Assert.NotEmpty(e.RecoveryCodes);
        Assert.Equal(e.RecoveryCodes.Length, e.RecoveryCodes.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(e.RecoveryCodes.Length, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM app.recovery_code WHERE user_id = @u AND used_at IS NULL AND voided_at IS NULL", ("u", user)));

        // the factor is active
        Assert.Single(await R2.OkArrayAsync(await e.Client.GetAsync("/api/v1/account/mfa")));
        Assert.True((bool)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{user}")))["mfaEnrolled"]!);

        // stored hashed: no stored recovery-code row and no audit value holds any code in clear (with or without its dash)
        foreach (var code in e.RecoveryCodes)
        {
            foreach (var form in new[] { code, code.Replace("-", string.Empty, StringComparison.Ordinal) })
            {
                Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.recovery_code r WHERE r.user_id = @u AND to_jsonb(r)::text ILIKE '%' || @c || '%'", ("u", user), ("c", form)));
                Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event e WHERE to_jsonb(e)::text ILIKE '%' || @c || '%'", ("c", form)));
            }
        }

        // shown once: confirming the finished enrolment again (fresh browser, same sign-in ticket) is refused and returns no codes; no screen read returns them
        await AwayFromStepEdgeAsync();
        var again = await new ApiClient(fx.Api).PostAsync("/api/v1/auth/mfa/enrol/confirm", new { ticket = e.Ticket, enrolmentId = e.EnrolmentId, code = Totp.Code(e.Secret, StepNow()) });
        await R2.AssertStatusAsync((HttpStatusCode)422, again);
        var reads = new List<string>
        {
            await again.Content.ReadAsStringAsync(),
            await (await e.Client.GetAsync("/api/v1/account/mfa")).Content.ReadAsStringAsync(),
            await (await e.Client.GetAsync("/api/v1/auth/me")).Content.ReadAsStringAsync(),
            await (await admin.GetAsync($"/api/v1/users/{user}")).Content.ReadAsStringAsync(),
        };
        foreach (var code in e.RecoveryCodes)
        {
            Assert.DoesNotContain(reads, r => r.Contains(code, StringComparison.OrdinalIgnoreCase));
        }

        Assert.Equal(e.RecoveryCodes.Length, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM app.recovery_code WHERE user_id = @u AND used_at IS NULL AND voided_at IS NULL", ("u", user))); // no second batch was issued
    }

    [Fact] // PLT-13 AC2: a code 2 minutes off (four 30-second steps) is refused, at enrolment with a message naming the device clock; a code one step off (the configured window) is accepted at enrolment and at sign-in
    public async Task PLT13_AC2_GivenCodeTwoMinutesOff_WhenEnrollingAndSigningIn_ThenRefusedWithClockMessageAndOneStepWindowAccepted()
    {
        var o = await R2.OrgAsync(fx, "r6d-mfa");
        var (_, email) = await NewUserAsync(o, "Sky Skewed", BaselineRoles.Technician);
        var (c, status, ticket) = await PasswordStepAsync(o, email);
        Assert.Equal("mfa_enrolment_required", status);
        var start = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket }));
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var enrolmentId = (string)start["enrolmentId"]!;

        // enrolment: two minutes behind and two minutes ahead are refused with the clock hint
        await AwayFromStepEdgeAsync();
        foreach (var off in new[] { -4L, 4L })
        {
            var refused = await R4Assets.ProblemAsync(await c.PostAsync("/api/v1/auth/mfa/enrol/confirm", new { ticket, enrolmentId, code = Totp.Code(secret, StepNow() + off) }), (HttpStatusCode)422);
            Assert.Contains("clock", (string)refused["errors"]!["code"]![0]!, StringComparison.OrdinalIgnoreCase);
        }

        Assert.False(c.HasSession);
        // one step behind is inside the window
        await AwayFromStepEdgeAsync();
        var ok = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/mfa/enrol/confirm", new { ticket, enrolmentId, code = Totp.Code(secret, StepNow() - 1) }));
        Assert.True((bool)ok["signedIn"]!);

        // sign-in: two minutes off is refused (generic 401; the screen shows the clock hint for a refused code), one step ahead works
        var (s, signInStatus, mfaTicket) = await PasswordStepAsync(o, email);
        Assert.Equal("mfa_required", signInStatus);
        await AwayFromStepEdgeAsync();
        var skewed = await s.PostAsync("/api/v1/auth/mfa/verify", new { ticket = mfaTicket, code = Totp.Code(secret, StepNow() - 4), recoveryCode = (string?)null });
        Assert.Equal(HttpStatusCode.Unauthorized, skewed.StatusCode);
        Assert.Equal("failed", (string?)(await ApiClient.JsonAsync(skewed))["status"]);
        Assert.False(s.HasSession);
        await AwayFromStepEdgeAsync();
        var inWindow = await R2.OkJsonAsync(await s.PostAsync("/api/v1/auth/mfa/verify", new { ticket = mfaTicket, code = Totp.Code(secret, StepNow() + 1), recoveryCode = (string?)null }));
        Assert.Equal("signed_in", (string?)inWindow["status"]);
        Assert.True(s.HasSession);
    }

    [Fact] // PLT-13 AC3: a user who lost the device signs in with a recovery code (logged); the same code used again is refused; another unused code still works
    public async Task PLT13_AC3_GivenRecoveryCode_WhenUsedTwice_ThenFirstWorksAndIsLoggedAndReuseRefused()
    {
        var o = await R2.OrgAsync(fx, "r6d-mfa");
        var (user, email) = await NewUserAsync(o, "Lou Lostphone", BaselineRoles.Technician);
        var e = await EnrolAsync(o, email);
        var code = e.RecoveryCodes[0];

        var (first, status, ticket) = await PasswordStepAsync(o, email);
        Assert.Equal("mfa_required", status);
        var used = await R2.OkJsonAsync(await first.PostAsync("/api/v1/auth/mfa/verify", new { ticket, code = (string?)null, recoveryCode = code }));
        Assert.Equal("signed_in", (string?)used["status"]);
        Assert.True(first.HasSession);
        await R2.OkJsonAsync(await first.GetAsync("/api/v1/auth/me"));
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, SecurityActions.RecoveryCodeUsed, user));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.recovery_code WHERE user_id = @u AND used_at IS NOT NULL", ("u", user)));

        // reuse: refused like a wrong code, no session, not logged as a use
        var failedBefore = await R6.AuditCountAsync(fx, o.Org.OrgId, SecurityActions.MfaFailed, user);
        var (second, _, ticket2) = await PasswordStepAsync(o, email);
        var reuse = await second.PostAsync("/api/v1/auth/mfa/verify", new { ticket = ticket2, code = (string?)null, recoveryCode = code });
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        var body = await ApiClient.JsonAsync(reuse);
        Assert.Equal("failed", (string?)body["status"]);
        Assert.Equal(GenericFailure, (string?)body["detail"]);
        Assert.False(second.HasSession);
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, SecurityActions.RecoveryCodeUsed, user));
        Assert.Equal(failedBefore + 1, await R6.AuditCountAsync(fx, o.Org.OrgId, SecurityActions.MfaFailed, user));

        // control: the refusal is the reuse, not the account: another code of the batch works (same ticket, still valid)
        var other = await R2.OkJsonAsync(await second.PostAsync("/api/v1/auth/mfa/verify", new { ticket = ticket2, code = (string?)null, recoveryCode = e.RecoveryCodes[1] }));
        Assert.Equal("signed_in", (string?)other["status"]);
        Assert.Equal(2L, await R6.AuditCountAsync(fx, o.Org.OrgId, SecurityActions.RecoveryCodeUsed, user));
    }

    [Fact] // PLT-13 AC6: setting a password from the bundled common list or one recently used is refused at the field; a fresh one is accepted and the old one stops working
    public async Task PLT13_AC6_GivenPasswordPolicy_WhenSettingCommonOrRecentlyUsedPassword_ThenRejected()
    {
        var o = await R2.OrgAsync(fx, "r6d-pw-policy");
        await fx.AsAppAsync(o.Org.OrgId, c => Sql.ExecAsync(c, "UPDATE app.tenant_configuration SET password_min_length = 12, password_history_depth = 5, row_version = row_version + 1"), commit: true);
        var (user, email) = await NewUserAsync(o, "Pia Policy", BaselineRoles.Technician);
        var me = await fx.SessionAsync(o.Org.Code, email);

        // common passwords (offline bundled list, compared without case), long enough to pass the length rule
        foreach (var common in new[] { "passwordpassword", "PasswordPassword", "password1234" })
        {
            var p = await R4Assets.ProblemAsync(await me.PostAsync("/api/v1/account/password", new { currentPassword = fx.Password, newPassword = common }), (HttpStatusCode)422);
            Assert.Contains("too common", (string)p["errors"]!["password"]![0]!, StringComparison.Ordinal);
        }

        var fresh = "Policy-" + Guid.NewGuid().ToString("N")[..12] + "!";
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await me.PostAsync("/api/v1/account/password", new { currentPassword = fx.Password, newPassword = fresh }));
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, SecurityActions.PasswordChanged, user));

        // recently used: the previous password and the current one are refused
        foreach (var recent in new[] { fx.Password, fresh })
        {
            var p = await R4Assets.ProblemAsync(await me.PostAsync("/api/v1/account/password", new { currentPassword = fresh, newPassword = recent }), (HttpStatusCode)422);
            Assert.Contains("not used recently", (string)p["errors"]!["password"]![0]!, StringComparison.Ordinal);
        }

        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, SecurityActions.PasswordChanged, user)); // refusals changed nothing
        // the accepted password is the one in force
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fx.Password })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await new ApiClient(fx.Api).PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fresh })).StatusCode);
    }

    [Fact] // PLT-13 AC7: removing the only active second factor is blocked; with a second factor present one can be removed (audited), and the last one is blocked again
    public async Task PLT13_AC7_GivenOneActiveFactor_WhenRemovingIt_ThenBlocked()
    {
        var o = await R2.OrgAsync(fx, "r6d-mfa");
        var (user, email) = await NewUserAsync(o, "Fay Onefactor", BaselineRoles.Technician);
        var e = await EnrolAsync(o, email);
        var factors = await R2.OkArrayAsync(await e.Client.GetAsync("/api/v1/account/mfa"));
        var only = Guid.Parse((string)Assert.Single(factors)!["id"]!);
        const string active = "SELECT count(*) FROM app.mfa_factor WHERE user_id = @u AND active AND verified_at IS NOT NULL";

        var refused = await R3.ProblemAsync(HttpStatusCode.Conflict, await e.Client.PostAsync($"/api/v1/account/mfa/{only}/remove", null));
        Assert.Contains("only second factor", (string)refused["detail"]!, StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, active, ("u", user)));

        // control: a second verified factor (data setup) makes removal of one allowed
        var spare = Ids.New();
        await fx.AsAppAsync(o.Org.OrgId, c => Sql.ExecAsync(c, """
            INSERT INTO app.mfa_factor (org_id, id, user_id, kind, label, enrolled_at, verified_at, active, secret_enc, created_by, updated_by)
            VALUES (@o, @id, @u, 'authenticator_app', 'Spare phone', now(), now(), true, @s, @sys, @sys)
            """, ("o", o.Org.OrgId), ("id", spare), ("u", user), ("s", RandomNumberGenerator.GetBytes(32)), ("sys", SystemActor.Id)), commit: true);
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await e.Client.PostAsync($"/api/v1/account/mfa/{spare}/remove", null));
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, "mfa_factor.removed", spare));
        await R3.ProblemAsync(HttpStatusCode.Conflict, await e.Client.PostAsync($"/api/v1/account/mfa/{only}/remove", null));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, active, ("u", user)));
        Assert.Equal(0L, await R6.AuditCountAsync(fx, o.Org.OrgId, "mfa_factor.removed", only));
    }

    // ---------------------------------------------------------------- PLT-15 users

    [Fact] // PLT-15 AC1: no delete route exists for users; a DELETE on a user's address is refused (405, delete-refused) and audited as a denied delete; the user is unchanged
    public async Task PLT15_AC1_GivenUser_WhenDeleteAttemptedByApi_ThenNoDeletePathRefused405AndAudited()
    {
        var o = await R2.OrgAsync(fx, "r6d-user-del");
        var admin = await fx.AdminAsync(o);
        var endpoints = fx.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        Assert.Contains(endpoints, ep => ep.RoutePattern.RawText == "/api/v1/users/{id:guid}/deactivate"); // control: the scan sees the user routes
        Assert.DoesNotContain(endpoints, ep => (ep.RoutePattern.RawText ?? string.Empty).StartsWith("/api/v1/users", StringComparison.Ordinal)
            && ep.Metadata.GetMetadata<HttpMethodMetadata>() is { } m && m.HttpMethods.Contains("DELETE", StringComparer.OrdinalIgnoreCase));

        var p = await R3.ProblemAsync(HttpStatusCode.MethodNotAllowed, await admin.SendAsync(HttpMethod.Delete, $"/api/v1/users/{o.Org.TechId}", null));
        Assert.Equal("urn:wrenchwell:problem:delete-refused", (string?)p["type"]);
        Assert.Contains("Deactivate the user instead", (string)p["detail"]!, StringComparison.Ordinal);
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, SecurityActions.DeleteDenied, o.Org.TechId));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @u AND entity_type = 'app_user' AND actor_id = @actor",
            ("a", SecurityActions.DeleteDenied), ("u", o.Org.TechId), ("actor", o.Org.AdminId)));
        var after = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{o.Org.TechId}"));
        Assert.Equal("active", (string?)after["status"]);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.app_user WHERE id = @u", ("u", o.Org.TechId)));
    }

    [Fact] // PLT-15 AC2: deactivation with a reason: the user's open session is refused on its next request, the API key they own and an operator's badge stop working, the name and id stay on history, and the event is audited
    public async Task PLT15_AC2_GivenUserWithSessionKeyAndBadge_WhenDeactivated_ThenNextRequestRefusedKeysAndBadgeStopAndHistoryKept()
    {
        var o = await R2.OrgAsync(fx, "r6d-deact");
        var admin = await fx.AdminAsync(o);
        var (user, email) = await NewUserAsync(o, "Dora Departing", BaselineRoles.Planner);
        var session = await fx.SessionAsync(o.Org.Code, email);
        await R2.OkJsonAsync(await session.GetAsync("/api/v1/auth/me"));
        var account = await R6.ServiceAccountAsync(admin, user, "Dora feed " + Short(), "assets.view");
        var key = (string)(await R6.KeyAsync(admin, account, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10)))["key"]!;
        using var machine = R6.Machine(fx, key);
        Assert.Equal(HttpStatusCode.OK, (await machine.GetAsync("/api/v1/assets")).StatusCode);
        var op = await fx.OperatorAsync(o.Org.OrgId, "Otto Operator", $"otto.{Short()}@{o.Org.Code}.test");
        var badgeCode = await R5Labels.IssueBadgeAsync(admin, op);
        var (badge, badgeRes) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, badgeCode, "2580");
        await R2.OkJsonAsync(badgeRes);
        await R2.OkJsonAsync(await badge.GetAsync("/api/v1/auth/me"));

        await DeactivateAsync(admin, user, "Left the company");
        await DeactivateAsync(admin, op, "Contract ended");

        // the next request of each open session is refused; the owned key and the badge stop working
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await badge.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await machine.GetAsync("/api/v1/assets")).StatusCode);
        var (_, badgeAgain) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, badgeCode, "2580", "qa-tablet-7");
        Assert.NotEqual(HttpStatusCode.OK, badgeAgain.StatusCode);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.session WHERE user_id = ANY(@u) AND ended_at IS NULL", ("u", new[] { user, op })));

        // audited with the reason
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'user.deactivated' AND entity_id = @u AND reason = 'Left the company' AND actor_id = @a",
            ("u", user), ("a", o.Org.AdminId)));
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, "user.deactivated", op));

        // name and permanent identifier stay on the record and on history written by the person
        var detail = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{user}"));
        Assert.Equal((user.ToString(), "Dora Departing", "deactivated"), ((string)detail["id"]!, (string)detail["fullName"]!, (string)detail["status"]!));
        Assert.True(await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE actor_id = @u AND actor_name = 'Dora Departing'", ("u", user)) >= 1);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE actor_id = @u AND actor_name <> 'Dora Departing'", ("u", user)));
        var listed = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/users?status=deactivated&pageSize=100"));
        Assert.Contains(listed["items"]!.AsArray(), i => (string?)i!["id"] == user.ToString() && (string?)i["fullName"] == "Dora Departing");
    }

    [Fact] // PLT-15 AC3: inviting a user and changing their role are audit events with actor, time and the old and new values
    public async Task PLT15_AC3_GivenAdministrator_WhenInvitingChangingRoleAndWithdrawingAnotherInvitation_ThenEachAuditedWithActorTimeOldAndNewValues()
    {
        var o = await R2.OrgAsync(fx, "r6d-user-log");
        var admin = await fx.AdminAsync(o);
        var techRole = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Technician);
        var plannerRole = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Planner);
        var email = $"ivy.{Short()}@{o.Org.Code}.test";
        var invited = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users", new { fullName = "Ivy Invitee", email, roleId = techRole, allSites = true }));
        var user = Guid.Parse((string)invited["userId"]!);

        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{user}/role-assignments", new { roleId = plannerRole, allSites = true, siteIds = (Guid[]?)null, reason = "Moved to planning" }));
        var assignments = (await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{user}")))["assignments"]!.AsArray();
        var techAssignment = (string)assignments.Single(a => (string?)a!["roleName"] == BaselineRoles.Technician)!["id"]!;
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.PostAsync($"/api/v1/users/role-assignments/{techAssignment}/revoke", new { reason = "Moved to planning" }));

        // each event: actor, server time, old value (or none for a creation) and new value (or none for a removal)
        Task<List<string>> EventsAsync(string action) => fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT actor_id::text, (occurred_at IS NOT NULL)::text, coalesce(old_value::text, '-'), coalesce(new_value::text, '-'), coalesce(reason, '-') FROM audit.audit_event WHERE action = @a AND entity_id = @u ORDER BY seq",
            ("a", action), ("u", user)));

        var invite = Assert.Single(await EventsAsync("user.invited")).Split('|');
        Assert.Equal(o.Org.AdminId.ToString(), invite[0]);
        Assert.Equal("true", invite[1]);
        Assert.Equal("-", invite[2]);
        Assert.Contains(email, invite[3], StringComparison.Ordinal);
        Assert.Contains("Ivy Invitee", invite[3], StringComparison.Ordinal);

        var grants = await EventsAsync("role_assignment.granted");
        var toPlanner = Assert.Single(grants, g => g.Contains(BaselineRoles.Planner, StringComparison.Ordinal)).Split('|');
        Assert.Equal(o.Org.AdminId.ToString(), toPlanner[0]);
        Assert.Equal("-", toPlanner[2]);
        Assert.Contains(BaselineRoles.Planner, toPlanner[3], StringComparison.Ordinal);
        Assert.Equal("Moved to planning", toPlanner[4]);

        var revoked = Assert.Single(await EventsAsync("role_assignment.revoked")).Split('|');
        Assert.Equal(o.Org.AdminId.ToString(), revoked[0]);
        Assert.Contains(BaselineRoles.Technician, revoked[2], StringComparison.Ordinal);
        Assert.Equal("-", revoked[3]);
        Assert.Equal("Moved to planning", revoked[4]);

        // withdraw another invitation (D82): audited with old and new values and the reason; the link stops working
        var other = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users", new { fullName = "Wes Withdrawn", email = $"wes.{Short()}@{o.Org.Code}.test", roleId = techRole, allSites = true }));
        var otherId = Guid.Parse((string)other["userId"]!);
        var token = LinkTokens.Of((string)other["acceptPath"]!);
        var row = (int)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{otherId}")))["rowVersion"]!;
        await R2.AssertStatusAsync((HttpStatusCode)422, await admin.PostAsync($"/api/v1/users/{otherId}/invitation/withdraw", new { reason = "", rowVersion = row }));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.PostAsync($"/api/v1/users/{otherId}/invitation/withdraw", new { reason = "Hired elsewhere", rowVersion = row }));
        var withdrawn = Assert.Single(await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT actor_id::text, old_value->>'status', new_value->>'status', reason FROM audit.audit_event WHERE action = 'invitation.withdrawn' AND entity_id = @u", ("u", otherId)))).Split('|');
        Assert.Equal([o.Org.AdminId.ToString(), "pending", "withdrawn", "Hired elsewhere"], withdrawn);
        var peek = await new ApiClient(fx.Api).GetAsync($"/api/v1/auth/invitations/{token}");
        Assert.Equal(HttpStatusCode.NotFound, peek.StatusCode);
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/users/{otherId}/invitation/withdraw", new { reason = "Again", rowVersion = row }));
    }

    [Fact] // PLT-15 AC4: a deactivated user's email given to a new person creates a new identity; history (as actor and as subject) still resolves to the original person
    public async Task PLT15_AC4_GivenDeactivatedUsersEmailReused_WhenNewUserCreated_ThenHistoryStillResolvesToOriginal()
    {
        var o = await R2.OrgAsync(fx, "r6d-email-reuse");
        var admin = await fx.AdminAsync(o);
        var email = $"reuse.{Short()}@{o.Org.Code}.test";
        var original = await fx.CreateUserAsync(o.Org.OrgId, "Orla Original", email, BaselineRoles.Technician);
        var originalSession = await fx.SessionAsync(o.Org.Code, email);
        await R2.OkJsonAsync(await originalSession.GetAsync("/api/v1/auth/me"));
        await DeactivateAsync(admin, original);
        const string historySql = "SELECT count(*) FROM audit.audit_event WHERE actor_id = @u OR entity_id = @u";
        var history = await fx.CountAsync(o.Org.OrgId, historySql, ("u", original));
        var asActor = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE actor_id = @u AND actor_name = 'Orla Original'", ("u", original));
        Assert.True(asActor >= 1);

        var techRole = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Technician);
        var created = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users", new { fullName = "Nina Newcomer", email, roleId = techRole, allSites = true }));
        var newcomer = Guid.Parse((string)created["userId"]!);
        Assert.NotEqual(original, newcomer);

        // the original's history is untouched and still names the original person
        Assert.Equal(history, await fx.CountAsync(o.Org.OrgId, historySql, ("u", original)));
        Assert.Equal(asActor, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE actor_id = @u AND actor_name = 'Orla Original'", ("u", original)));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE actor_id = @n", ("n", newcomer)));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @n AND action IN ('user.deactivated', 'security.sign_in')", ("n", newcomer)));
        var then = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{original}"));
        Assert.Equal(("Orla Original", "deactivated"), ((string)then["fullName"]!, (string)then["status"]!));
        var now = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{newcomer}"));
        Assert.Equal(("Nina Newcomer", "invited"), ((string)now["fullName"]!, (string)now["status"]!));
        // the original cannot be reactivated onto the address now held by the new person
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/users/{original}/reactivate", new { reason = "Rehired", rowVersion = await RowVersionAsync(admin, original) }));
    }

    [Fact] // PLT-15 AC7: A's administrator opening or deactivating a user of B gets 404 identical to a never-existing id; nothing changes in B
    public async Task PLT15_AC7_GivenUserOfOtherOrganization_WhenDeactivated_Then404AndNothingChangedInB()
    {
        var a = await R2.OrgAsync(fx, "r6d-x-a");
        var b = await R2.OrgAsync(fx, "r6d-x-b");
        var adminA = await fx.AdminAsync(a);
        var bPath = $"/api/v1/users/{b.Org.TechId}/deactivate";

        var cross = await adminA.PostAsync(bPath, new { reason = "Not ours", rowVersion = 1 });
        var random = await adminA.PostAsync($"/api/v1/users/{Guid.CreateVersion7()}/deactivate", new { reason = "Not ours", rowVersion = 1 });
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, random.StatusCode);
        Assert.Equal((await WithoutTraceAsync(random)).ToJsonString(), (await WithoutTraceAsync(cross)).ToJsonString());
        Assert.Equal(HttpStatusCode.NotFound, (await adminA.GetAsync($"/api/v1/users/{b.Org.TechId}")).StatusCode);

        Assert.Equal(1L, await fx.CountAsync(b.Org.OrgId, "SELECT count(*) FROM app.app_user WHERE id = @u AND status = 'active'", ("u", b.Org.TechId)));
        Assert.Equal(0L, await R6.AuditCountAsync(fx, b.Org.OrgId, "user.deactivated", b.Org.TechId));
        Assert.Equal(0L, await fx.CountAsync(b.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE new_value ->> 'path' = @p", ("p", bPath)));
        Assert.Equal(1L, await DeniedAsync(a.Org.OrgId, a.Org.AdminId, "POST", bPath)); // the probe is recorded in A
        var bAdmin = await fx.AdminAsync(b);
        Assert.Equal("active", (string?)(await R2.OkJsonAsync(await bAdmin.GetAsync($"/api/v1/users/{b.Org.TechId}")))["status"]);
    }

    // ---------------------------------------------------------------- PLT-16 roles and permissions

    [Fact] // PLT-16 AC1: a Technician at site 1 only: view and create at site 1 succeed; view at site 2 and edit, approve, close, export and administer are refused, each refusal audited as permission denied (sign: no sign action in this release)
    public async Task PLT16_AC1_GivenTechnicianAtSiteOneOnly_WhenAttemptingEachActionAtBothSites_ThenOnlyGrantedSiteOneActionsSucceedAndDenialsAudited()
    {
        var o = await R2.OrgAsync(fx, "r6d-site-perm");
        var s = await fx.StructureAsync(o, " sp");
        var admin = await fx.AdminAsync(o);
        var mine = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Site one pump", "SP1-" + Short()));
        var theirs = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Site2Room, "Site two pump", "SP2-" + Short()));
        var (techId, techEmail) = await NewUserAsync(o, "Tess Siteone", BaselineRoles.Technician, [o.Org.SiteId]);
        var tech = await fx.SessionAsync(o.Org.Code, techEmail);

        // granted at site 1: view and create
        var view = await R4Assets.DetailAsync(tech, mine);
        await R4Assets.CreateAssetAsync(tech, R4Assets.NewAsset(s.PumpClass, s.Room1, "Tech pump", "SP1T-" + Short()));

        // site 2: not visible (answered like a missing record) and no create there
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await tech.GetAsync($"/api/v1/assets/{theirs}"));
        var site2Tag = "SP2T-" + Short();
        await R4.AssertProblemFieldAsync(await tech.PostAsync("/api/v1/assets", R4Assets.NewAsset(s.PumpClass, s.Site2Room, "Tech pump two", site2Tag)), "locationId");
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset WHERE tag = @t", ("t", site2Tag)));

        // not granted anywhere: edit, approve, close, export, administer
        var approvePath = $"/api/v1/records/proposals/{R6.NewId()}/approve";
        var refused = new List<(string Method, string Path, HttpResponseMessage Response)>
        {
            ("PUT", $"/api/v1/assets/{mine}", await tech.PutAsync($"/api/v1/assets/{mine}", AssetEdits.Update(view, name: "Renamed by tech"))),
            ("POST", approvePath, await tech.PostAsync(approvePath, null)),
            ("POST", $"/api/v1/locations/{s.Room1}/close", await tech.PostAsync($"/api/v1/locations/{s.Room1}/close", new { reason = "QA close", rowVersion = 1 })),
            ("POST", "/api/v1/exports", await tech.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "asset", entityId = mine, formats = new[] { "electronic" } })),
            ("POST", $"/api/v1/users/{o.Org.AdminId}/mfa-reset", await tech.PostAsync($"/api/v1/users/{o.Org.AdminId}/mfa-reset", new { reason = "QA reset" })),
        };
        foreach (var (method, path, response) in refused)
        {
            await R2.AssertStatusAsync(HttpStatusCode.Forbidden, response);
            Assert.Equal(1L, await DeniedAsync(o.Org.OrgId, techId, method, path));
        }

        Assert.Equal(1L, await DeniedAsync(o.Org.OrgId, techId, "GET", $"/api/v1/assets/{theirs}"));
        Assert.Equal("Site one pump", (string)(await R4Assets.DetailAsync(admin, mine))["name"]!); // the refused edit changed nothing
    }

    [Fact] // PLT-16 AC2: a role with edit but without approve, close or export: edit works; approve (transfer, retention proposal), close and export are refused (sign: no sign action in this release)
    public async Task PLT16_AC2_GivenRoleWithEditButNotApproveOrExport_WhenAttemptingEach_ThenOnlyEditSucceeds()
    {
        var o = await R2.OrgAsync(fx, "r6d-edit-only");
        var s = await fx.StructureAsync(o, " eo");
        var admin = await fx.AdminAsync(o);
        var asset = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Editable pump", "EO-" + Short()));
        var role = await CustomRoleAsync(admin, "QA editor " + Short(), "assets.view", "assets.edit", "locations.view", "transfers.view", "records.view", "sites.view");
        var email = $"eddie.{Short()}@{o.Org.Code}.test";
        await fx.CreateUserWithRoleAsync(o.Org.OrgId, "Eddie Editor", email, role);
        var editor = await fx.SessionAsync(o.Org.Code, email);

        var view = await R4Assets.DetailAsync(editor, asset);
        var edited = await R2.OkJsonAsync(await editor.PutAsync($"/api/v1/assets/{asset}", AssetEdits.Update(view, name: "Edited pump")));
        Assert.Equal("Edited pump", (string)edited["name"]!);

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await editor.PostAsync($"/api/v1/transfers/{R6.NewId()}/approve", new { reason = "QA approve", rowVersion = 1 }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await editor.PostAsync($"/api/v1/records/proposals/{R6.NewId()}/approve", null));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await editor.PostAsync($"/api/v1/locations/{s.Room1}/close", new { reason = "QA close", rowVersion = 1 }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await editor.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "asset", entityId = asset, formats = new[] { "electronic" } }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await editor.GetAsync("/api/v1/exports"));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.export_manifest"));
    }

    [Fact] // PLT-16 AC3: a custom role assigned for one site takes effect on the user's next request (same session), only at that site; the role creation and the assignment are audited
    public async Task PLT16_AC3_GivenCustomRoleAssignedForSite_WhenUsersNextRequest_ThenPermissionsInEffectAtThatSiteAndAudited()
    {
        var o = await R2.OrgAsync(fx, "r6d-custom-role");
        var s = await fx.StructureAsync(o, " cr");
        var admin = await fx.AdminAsync(o);
        var here = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Here pump", "CR1-" + Short()));
        var there = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Site2Room, "There pump", "CR2-" + Short()));
        var (user, email) = await NewUserAsync(o, "Remy Requester", BaselineRoles.Requester);
        var client = await fx.SessionAsync(o.Org.Code, email);

        // before: viewing works, editing is refused
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await client.PutAsync($"/api/v1/assets/{here}", AssetEdits.Update(await R4Assets.DetailAsync(client, here), name: "Here pump edited")));

        var roleName = "QA site editor " + Short();
        var role = await CustomRoleAsync(admin, roleName, "assets.view", "assets.edit");
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{user}/role-assignments", new { roleId = role, allSites = false, siteIds = new[] { o.Org.SiteId }, reason = "Site one edits" }));

        // next request of the same session: edit at site 1 works, at site 2 it is still refused
        var edited = await R2.OkJsonAsync(await client.PutAsync($"/api/v1/assets/{here}", AssetEdits.Update(await R4Assets.DetailAsync(client, here), name: "Here pump edited")));
        Assert.Equal("Here pump edited", (string)edited["name"]!);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await client.PutAsync($"/api/v1/assets/{there}", AssetEdits.Update(await R4Assets.DetailAsync(client, there), name: "There pump edited")));
        Assert.Equal("There pump", (string)(await R4Assets.DetailAsync(admin, there))["name"]!);

        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'role.created' AND entity_id = @r AND actor_id = @a", ("r", role), ("a", o.Org.AdminId)));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'role_assignment.granted' AND entity_id = @u AND actor_id = @a AND new_value::text LIKE '%' || @n || '%' AND reason = 'Site one edits'",
            ("u", user), ("a", o.Org.AdminId), ("n", roleName)));
    }

    [Fact] // PLT-16 AC4: an administrator cannot grant themselves a role, widen their own site scope or remove their own assignment; each attempt is refused and audited, nothing is written
    public async Task PLT16_AC4_GivenAdministrator_WhenGrantingOrWideningOwnAccess_ThenRefusedAndAudited()
    {
        var o = await R2.OrgAsync(fx, "r6d-self-grant");
        var admin = await fx.AdminAsync(o);
        var me = o.Org.AdminId;
        var auditor = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Auditor);
        const string assignments = "SELECT count(*) FROM app.role_assignment WHERE user_id = @u";
        var before = await fx.CountAsync(o.Org.OrgId, assignments, ("u", me));
        var grantPath = $"/api/v1/users/{me}/role-assignments";

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.PostAsync(grantPath, new { roleId = auditor, allSites = false, siteIds = new[] { o.Org.SiteId }, reason = "Self grant" }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.PostAsync(grantPath, new { roleId = auditor, allSites = true, siteIds = (Guid[]?)null, reason = "Widen my own scope" }));
        var own = (string)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{me}")))["assignments"]![0]!["id"]!;
        var revokePath = $"/api/v1/users/role-assignments/{own}/revoke";
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.PostAsync(revokePath, new { reason = "Change my own role" }));

        Assert.Equal(before, await fx.CountAsync(o.Org.OrgId, assignments, ("u", me)));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action IN ('role_assignment.granted', 'role_assignment.revoked') AND entity_id = @u AND actor_id = @u", ("u", me)));
        Assert.Equal(2L, await DeniedAsync(o.Org.OrgId, me, "POST", grantPath));
        Assert.Equal(1L, await DeniedAsync(o.Org.OrgId, me, "POST", revokePath));

        // control: the same administrator may grant that role to someone else
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{o.Org.TechId}/role-assignments", new { roleId = auditor, allSites = true, siteIds = (Guid[]?)null, reason = "Audit cover" }));
    }

    [Fact] // PLT-16 AC5: the only all-sites administrator cannot remove their own Administrator assignment, another administrator cannot remove it, and the Administrator role cannot lose user administration
    public async Task PLT16_AC5_GivenOnlyActiveAdministrator_WhenRemovingTheirRole_ThenRefused()
    {
        var org = await fx.SeedOrgAsync("qa-r6d-last-admin", "QA r6d last administrator");
        var admin = await fx.SessionAsync(org.Code, org.AdminEmail);
        var managerEmail = $"mona.{Short()}@{org.Code}.test";
        await fx.CreateUserAsync(org.OrgId, "Mona Manager", managerEmail, BaselineRoles.Administrator, [org.SiteId]); // administers one site only
        var manager = await fx.SessionAsync(org.Code, managerEmail);
        var adminAssignment = (string)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{org.AdminId}")))["assignments"]![0]!["id"]!;
        var revokePath = $"/api/v1/users/role-assignments/{adminAssignment}/revoke";

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.PostAsync(revokePath, new { reason = "Stepping down" }));
        var p = await R3.ProblemAsync(HttpStatusCode.Conflict, await manager.PostAsync(revokePath, new { reason = "Taking over" }));
        Assert.Contains("last administrator", (string)p["detail"]!, StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(org.OrgId, "SELECT count(*) FROM app.role_assignment WHERE id = @a AND effective_to IS NULL", ("a", Guid.Parse(adminAssignment))));
        Assert.Equal(0L, await fx.CountAsync(org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'role_assignment.revoked' AND entity_id = @u", ("u", org.AdminId)));

        // the Administrator role itself cannot drop user administration
        var adminRole = await fx.RoleIdAsync(org.OrgId, BaselineRoles.Administrator);
        var role = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/roles/{adminRole}"));
        var without = role["permissions"]!.AsArray().Select(x => (string)x!).Where(k => k != "users.administer").ToArray();
        var edit = await admin.PutAsync($"/api/v1/roles/{adminRole}", new
        {
            name = (string)role["name"]!, description = (string?)role["description"], sessionTimeoutOverrideMinutes = (int?)role["sessionTimeoutOverrideMinutes"], permissions = without, rowVersion = (int)role["rowVersion"]!,
        });
        Assert.NotNull((await R4Assets.ProblemAsync(edit, (HttpStatusCode)422))["errors"]!["permissions"]);
        Assert.Contains("users.administer", (await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/roles/{adminRole}")))["permissions"]!.AsArray().Select(x => (string?)x));
        await R2.OkJsonAsync(await admin.GetAsync("/api/v1/users")); // still an administrator
    }

    [Fact] // PLT-16 AC7: a new organization's role list holds the WOM-41 baseline roles
    public async Task PLT16_AC7_GivenNewOrganization_WhenRoleListOpens_ThenBaselineRolesExist()
    {
        var o = await R2.OrgAsync(fx, "r6d-baseline-roles");
        var admin = await fx.AdminAsync(o);
        var roles = await R2.OkArrayAsync(await admin.GetAsync("/api/v1/roles"));
        string[] wom41 = ["Requester", "Technician", "Planner/Scheduler", "Supervisor/Approver", "Storeroom", "Administrator", "Read-only/Auditor"];
        foreach (var name in wom41)
        {
            var role = Assert.Single(roles, r => (string?)r!["name"] == name);
            Assert.True((bool)role!["baseline"]!, $"{name} is a baseline role");
            Assert.Equal("active", (string?)role["status"]);
        }
    }

    [Fact] // PLT-16 AC8: A's administrator assigning a role id of organization B is refused exactly like a never-existing role id; nothing is written in A or B
    public async Task PLT16_AC8_GivenRoleIdOfOtherOrganization_WhenAssigned_ThenRefusedLikeUnknownRoleAndNothingWritten()
    {
        var a = await R2.OrgAsync(fx, "r6d-role-x-a");
        var b = await R2.OrgAsync(fx, "r6d-role-x-b");
        var adminA = await fx.AdminAsync(a);
        var bRole = await fx.RoleIdAsync(b.Org.OrgId, BaselineRoles.Planner);
        const string assignments = "SELECT count(*) FROM app.role_assignment WHERE user_id = @u";
        var beforeA = await fx.CountAsync(a.Org.OrgId, assignments, ("u", a.Org.TechId));
        var beforeB = await fx.CountAsync(b.Org.OrgId, "SELECT count(*) FROM app.role_assignment WHERE role_id = @r", ("r", bRole));
        var path = $"/api/v1/users/{a.Org.TechId}/role-assignments";

        var cross = await adminA.PostAsync(path, new { roleId = bRole, allSites = true, siteIds = (Guid[]?)null, reason = "Foreign role" });
        var unknown = await adminA.PostAsync(path, new { roleId = Guid.CreateVersion7(), allSites = true, siteIds = (Guid[]?)null, reason = "Foreign role" });
        Assert.False(cross.IsSuccessStatusCode);
        Assert.Equal(unknown.StatusCode, cross.StatusCode);
        Assert.Equal((await WithoutTraceAsync(unknown)).ToJsonString(), (await WithoutTraceAsync(cross)).ToJsonString()); // no hint that the role exists elsewhere

        Assert.Equal(beforeA, await fx.CountAsync(a.Org.OrgId, assignments, ("u", a.Org.TechId)));
        Assert.Equal(beforeB, await fx.CountAsync(b.Org.OrgId, "SELECT count(*) FROM app.role_assignment WHERE role_id = @r", ("r", bRole)));
        Assert.Equal(0L, await fx.CountAsync(a.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'role_assignment.granted' AND entity_id = @u AND reason = 'Foreign role'", ("u", a.Org.TechId)));
        Assert.Equal(0L, await fx.CountAsync(b.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE reason = 'Foreign role'"));
    }
}
