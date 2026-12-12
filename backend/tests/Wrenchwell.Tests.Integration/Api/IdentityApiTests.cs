using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Api;

/// <summary>Sign-in, MFA, CSRF and cross-organization behaviour through the real API pipeline (in process, no ports).</summary>
public sealed class IdentityApiTests(TestDatabase fx)
{
    private const string GenericFailure = "We could not sign you in with those details. Check them and try again.";

    private static async Task<JsonObject> Json(HttpResponseMessage res) => await ApiClient.JsonAsync(res);

    // ---------------------------------------------------------------- PLT-13 sign-in

    [Fact] // PLT-13: Given an invited, active user without a factor, When they sign in and enrol TOTP, Then /auth/me lists their permissions
    public async Task PLT13_GivenNewUser_WhenSigningInWithMfaEnrolment_ThenMeListsPermissions()
    {
        var client = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var res = await client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var me = await Json(res);
        Assert.Equal(fx.Alpha.AdminId.ToString(), (string?)me["user"]!["id"]);
        Assert.Equal(fx.Alpha.Code, (string?)me["organization"]!["code"]);
        var permissions = me["permissions"]!.AsArray().Select(p => (string)p!).ToList();
        Assert.Contains("users.administer", permissions);
        Assert.Contains("roles.view", permissions);
        Assert.Equal(permissions.Order(StringComparer.Ordinal), permissions);
    }

    [Fact] // PLT-13 negative: no session cookie -> 401 on a signed-in endpoint
    public async Task PLT13_GivenNoSession_WhenCallingMe_ThenUnauthorized()
    {
        var res = await new ApiClient(fx.Api).GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact] // PLT-13: wrong password and unknown email give the same 401 body (no account enumeration)
    public async Task PLT13_GivenWrongPasswordOrUnknownEmail_WhenSigningIn_ThenSameGeneric401()
    {
        var email = $"enum-{Guid.NewGuid():N}@qa-alpha.test";
        await fx.CreateUserAsync(fx.Alpha.OrgId, "Enum Probe", email, BaselineRoles.Technician);
        var client = new ApiClient(fx.Api);

        var wrong = await client.PostAsync("/api/v1/auth/sign-in", new { organization = fx.Alpha.Code, email, password = fx.Password + "-wrong" });
        var unknown = await client.PostAsync("/api/v1/auth/sign-in", new { organization = fx.Alpha.Code, email = "nobody-" + email, password = fx.Password });
        var unknownOrg = await client.PostAsync("/api/v1/auth/sign-in", new { organization = "qa-no-such-org", email, password = fx.Password });

        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownOrg.StatusCode);
        var wrongBody = await Json(wrong);
        Assert.Equal(GenericFailure, (string?)wrongBody["detail"]);
        Assert.Equal("failed", (string?)wrongBody["status"]);
        Assert.Equal(wrongBody.ToJsonString(), (await Json(unknown)).ToJsonString());
        Assert.Equal(wrongBody.ToJsonString(), (await Json(unknownOrg)).ToJsonString());
    }

    [Fact] // PLT-13: the configured threshold of wrong passwords locks the account (423 + lockedUntil); the right password is then refused too
    public async Task PLT13_GivenThresholdWrongPasswords_WhenSigningIn_ThenLocked423WithLockedUntil()
    {
        var email = $"lock-{Guid.NewGuid():N}@qa-alpha.test";
        await fx.CreateUserAsync(fx.Alpha.OrgId, "Lock Probe", email, BaselineRoles.Technician);
        var threshold = await fx.AsAppAsync(fx.Alpha.OrgId, c => Sql.ScalarAsync<int>(c, "SELECT lockout_threshold FROM app.tenant_configuration"));
        Assert.True(threshold >= 2);
        var client = new ApiClient(fx.Api);
        var body = new { organization = fx.Alpha.Code, email, password = fx.Password + "-wrong" };

        for (var i = 1; i < threshold; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/v1/auth/sign-in", body)).StatusCode);
        }

        var locked = await client.PostAsync("/api/v1/auth/sign-in", body);
        Assert.Equal((HttpStatusCode)423, locked.StatusCode);
        var json = await Json(locked);
        Assert.Equal("locked", (string?)json["status"]);
        Assert.True(DateTimeOffset.Parse((string)json["lockedUntil"]!, System.Globalization.CultureInfo.InvariantCulture) > DateTimeOffset.UtcNow);

        var right = await client.PostAsync("/api/v1/auth/sign-in", new { organization = fx.Alpha.Code, email, password = fx.Password });
        Assert.Equal((HttpStatusCode)423, right.StatusCode);
    }

    // ---------------------------------------------------------------- CSRF (decision D20)

    [Fact]
    public async Task CSRF_GivenUnsafeApiRequestWithoutXsrfHeader_WhenPosting_Then403()
    {
        var client = new ApiClient(fx.Api);
        var body = new { organization = fx.Alpha.Code, email = "x@qa-alpha.test", password = "irrelevant-password" };
        var res = await client.PostAsync("/api/v1/auth/sign-in", body, echoXsrf: false);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal("urn:wrenchwell:problem:forbidden", (string?)(await Json(res))["type"]);

        client.DropCookie("XSRF-TOKEN");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/v1/auth/sign-in", body)).StatusCode);

        // control: the same request with the token echoed passes the CSRF check (and fails sign-in normally)
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).PostAsync("/api/v1/auth/sign-in", body)).StatusCode);
    }

    // ---------------------------------------------------------------- PLT-09 cross-organization

    /// <summary>
    /// PLT-09 AC1: an administrator of A asking for a user of B gets 404 with a body identical (except traceId) to a
    /// never-existing id, and the denial is audited as security.access_denied in A (and nothing is written in B).
    /// </summary>
    // PLT-10 AC1: cross-tenant API read refused
    [Fact]
    public async Task PLT09_AC1_GivenAdminOfA_WhenGettingUserOfB_Then404IdenticalToRandomId_AndAccessDeniedAuditedInA()
    {
        var client = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        const string countSql = "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value ->> 'path' = @p";
        var bPath = $"/api/v1/users/{fx.Bravo.TechId}";
        var randomPath = $"/api/v1/users/{Guid.CreateVersion7()}";

        // control: A's own user is found
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/users/{fx.Alpha.TechId}")).StatusCode);

        var cross = await client.GetAsync(bPath);
        var random = await client.GetAsync(randomPath);
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, random.StatusCode);
        var crossBody = await Json(cross);
        var randomBody = await Json(random);
        Assert.NotNull(crossBody["traceId"]);
        crossBody.Remove("traceId");
        randomBody.Remove("traceId");
        Assert.Equal(randomBody.ToJsonString(), crossBody.ToJsonString());
        Assert.DoesNotContain("User", crossBody.ToJsonString(), StringComparison.Ordinal);

        var inA = await fx.AsAppAsync(fx.Alpha.OrgId, c => Sql.ScalarAsync<long>(c, countSql + " AND actor_id = @u",
            ("a", SecurityActions.AccessDenied), ("p", bPath), ("u", fx.Alpha.AdminId)));
        var inB = await fx.AsAppAsync(fx.Bravo.OrgId, c => Sql.ScalarAsync<long>(c, countSql, ("a", SecurityActions.AccessDenied), ("p", bPath)));
        Assert.Equal(1, inA);
        Assert.Equal(0, inB);
    }

    /// <summary>PLT-09 AC5: the same email exists in A and B; each person signs in to their own organization.</summary>
    [Fact]
    public async Task PLT09_AC5_GivenSameEmailInTwoOrganizations_WhenEachSignsIn_ThenEachLandsInTheirOwnOrganization()
    {
        const string email = "shared.person@qa-shared.test";
        var inA = await fx.CreateUserAsync(fx.Alpha.OrgId, "Shared In Alpha", email, BaselineRoles.Technician);
        var inB = await fx.CreateUserAsync(fx.Bravo.OrgId, "Shared In Bravo", email, BaselineRoles.Technician);

        foreach (var (org, userId) in new[] { (fx.Alpha.Code, inA), (fx.Bravo.Code, inB) })
        {
            var client = await fx.SessionAsync(org, email);
            var me = await Json(await client.GetAsync("/api/v1/auth/me"));
            Assert.Equal(org, (string?)me["organization"]!["code"]);
            Assert.Equal(userId.ToString(), (string?)me["user"]!["id"]);
        }
    }

    /// <summary>PLT-09 AC4: a suspended organization refuses sign-in (403 org_inactive) and its existing sessions stop working.</summary>
    [Fact]
    public async Task PLT09_AC4_GivenSuspendedOrganization_WhenSigningIn_Then403OrgInactive()
    {
        var org = await fx.SeedOrgAsync("qa-suspend", "Suspended Test Org");
        var session = await fx.SessionAsync(org.Code, org.AdminEmail);
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/v1/auth/me")).StatusCode); // control before suspension

        await using (var op = await fx.OpenAsync(DbRole.Operator))
        {
            Assert.Equal(1, await Sql.ExecAsync(op, "UPDATE platform.organization SET status = 'suspended', row_version = row_version + 1, updated_by = @a WHERE id = @id",
                ("a", SystemActor.Id), ("id", org.OrgId)));
        }

        var res = await new ApiClient(fx.Api).PostAsync("/api/v1/auth/sign-in", new { organization = org.Code, email = org.TechEmail, password = fx.Password });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal("org_inactive", (string?)(await Json(res))["status"]);
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    // ---------------------------------------------------------------- PLT-15 users

    /// <summary>
    /// PLT-15 in its own organization: self-deactivation 403; missing reason 422; the last all-sites administrator
    /// cannot be deactivated (409, attempted by a site-scoped user manager); a deactivated user cannot sign in.
    /// </summary>
    // PLT-15 AC6: the only active administrator cannot deactivate themselves (403) nor be deactivated by another (409)
    [Fact]
    public async Task PLT15_GivenUserAdministration_WhenDeactivating_ThenSelf403_NoReason422_LastAdmin409_DeactivatedCannotSignIn()
    {
        var org = await fx.SeedOrgAsync("qa-delta", "Delta Test Org");
        var admin = await fx.SessionAsync(org.Code, org.AdminEmail);

        // custom site-scoped "user manager" role (users.view + users.administer on one site only)
        var roleRes = await admin.PostAsync("/api/v1/roles", new { name = "QA user manager", description = "site-scoped user admin", sessionTimeoutOverrideMinutes = (int?)null, permissions = new[] { "users.view", "users.administer" }, rowVersion = (int?)null });
        Assert.Equal(HttpStatusCode.OK, roleRes.StatusCode);
        var roleId = Guid.Parse((string)(await Json(roleRes))["id"]!);
        var managerEmail = "manager@qa-delta.test";
        await fx.CreateUserWithRoleAsync(org.OrgId, "Mona Manager", managerEmail, roleId, [org.SiteId]);

        async Task<int> RowVersion(ApiClient c, Guid id) => (int)(await Json(await c.GetAsync($"/api/v1/users/{id}")))["rowVersion"]!;

        // self
        var self = await admin.PostAsync($"/api/v1/users/{org.AdminId}/deactivate", new { reason = "testing", rowVersion = await RowVersion(admin, org.AdminId) });
        Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);

        // reason required
        var techVersion = await RowVersion(admin, org.TechId);
        var noReason = await admin.PostAsync($"/api/v1/users/{org.TechId}/deactivate", new { reason = "   ", rowVersion = techVersion });
        Assert.Equal((HttpStatusCode)422, noReason.StatusCode);
        Assert.NotNull((await Json(noReason))["errors"]!["reason"]);

        // last administrator
        var manager = await fx.SessionAsync(org.Code, managerEmail);
        var lastAdmin = await manager.PostAsync($"/api/v1/users/{org.AdminId}/deactivate", new { reason = "testing", rowVersion = await RowVersion(manager, org.AdminId) });
        Assert.Equal(HttpStatusCode.Conflict, lastAdmin.StatusCode);
        Assert.Equal("active", (string?)(await Json(await admin.GetAsync($"/api/v1/users/{org.AdminId}")))["status"]);

        // deactivated users cannot sign in (control: the technician could before)
        var signIn = new { organization = org.Code, email = org.TechEmail, password = fx.Password };
        Assert.Equal(HttpStatusCode.OK, (await new ApiClient(fx.Api).PostAsync("/api/v1/auth/sign-in", signIn)).StatusCode);
        var ok = await admin.PostAsync($"/api/v1/users/{org.TechId}/deactivate", new { reason = "Left the company", rowVersion = techVersion });
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        var after = await new ApiClient(fx.Api).PostAsync("/api/v1/auth/sign-in", signIn);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        Assert.Equal(GenericFailure, (string?)(await Json(after))["detail"]);
    }

    // ---------------------------------------------------------------- PLT-16 roles

    [Fact] // PLT-16: a Technician lacks users.view -> 403 on the user list (control: the administrator gets 200)
    public async Task PLT16_GivenTechnician_WhenListingUsers_Then403()
    {
        var tech = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.TechEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync("/api/v1/users")).StatusCode);
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var list = await admin.GetAsync("/api/v1/users");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var ids = (await Json(list))["items"]!.AsArray().Select(i => (string)i!["id"]!).ToList();
        Assert.Contains(fx.Alpha.TechId.ToString(), ids);
        Assert.DoesNotContain(SystemActor.Id.ToString(), ids); // the reserved system actor row is never listed
    }

    [Fact] // PLT-16: a custom role saved with permissions shows exactly those permissions on GET /roles/{id}
    public async Task PLT16_GivenCustomRoleSavedWithPermissions_WhenRead_ThenPermissionsShown()
    {
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        string[] permissions = ["assets.view", "meters.create", "meters.view"];
        var save = await admin.PostAsync("/api/v1/roles", new { name = $"QA meter reader {Guid.NewGuid():N}"[..30], description = "reads meters", sessionTimeoutOverrideMinutes = 20, permissions, rowVersion = (int?)null });
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var id = (string)(await Json(save))["id"]!;

        var role = await Json(await admin.GetAsync($"/api/v1/roles/{id}"));
        Assert.Equal(permissions, role["permissions"]!.AsArray().Select(p => (string)p!).ToArray());
        Assert.False((bool)role["baseline"]!);
        Assert.Equal(20, (int?)role["sessionTimeoutOverrideMinutes"]);

        // negative: an unknown permission is refused with 422
        var bad = await admin.PostAsync("/api/v1/roles", new { name = "QA bad role", description = (string?)null, sessionTimeoutOverrideMinutes = (int?)null, permissions = new[] { "nothing.real" }, rowVersion = (int?)null });
        Assert.Equal((HttpStatusCode)422, bad.StatusCode);
    }
}
