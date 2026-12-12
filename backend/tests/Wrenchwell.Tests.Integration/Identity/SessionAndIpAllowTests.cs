using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// Session timeout and address allow-lists (PLT-19 AC2-AC6). The allow-list tests run on the R6 host, which takes the
/// client address from a test header (the in-process server has none).
/// </summary>
public sealed class SessionAndIpAllowTests(TestDatabase fx)
{
    private const string Inside = "203.0.113.25";
    private const string Outside = "198.51.100.77";

    private static async Task<HttpResponseMessage> PasswordStepAsync(TestDatabase fx, string org, string email, string ip)
    {
        var c = new ApiClient(R6.Host(fx));
        c.Headers[R6.RemoteIpHeader] = ip;
        return await c.PostAsync("/api/v1/auth/sign-in", new { organization = org, email, password = fx.Password });
    }

    private async Task<(Guid Id, string Email)> UserAsync(ApprovalOrg o, string name, string role)
    {
        var email = $"{name.Replace(' ', '.').ToLowerInvariant()}.{Guid.NewGuid():N}"[..36] + $"@{o.Org.Code}.test";
        return (await fx.CreateUserAsync(o.Org.OrgId, name, email, role), email);
    }

    [Fact] // PLT-19 AC3: a user with an allow-list of one range signing in from outside is refused with the generic message and a security event; inside works
    public async Task PLT19_AC3_GivenUserAllowList_WhenSigningInFromOutside_ThenGenericRefusalAndSecurityEvent()
    {
        var o = await R2.OrgAsync(fx, "r6-ip");
        var admin = await fx.AdminAsync(o);
        var (id, email) = await UserAsync(o, "Rita Ranged", BaselineRoles.Technician);
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{id}/ip-ranges", new { range = "203.0.113.0/24", description = "Plant network" }));

        var outside = await PasswordStepAsync(fx, o.Org.Code, email, Outside);
        Assert.Equal(HttpStatusCode.Unauthorized, outside.StatusCode);
        var wrongPassword = new ApiClient(R6.Host(fx));
        wrongPassword.Headers[R6.RemoteIpHeader] = Inside;
        var generic = await wrongPassword.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = "not-the-password-1" });
        Assert.Equal((string)(await ApiClient.JsonAsync(generic))["detail"]!, (string)(await ApiClient.JsonAsync(outside))["detail"]!); // same words as a wrong password
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.sign_in_ip_denied' AND entity_id = @u AND new_value->>'address' = @a", ("u", id), ("a", Outside)));

        // inside the range: the full sign-in (password, second factor enrolment, session) succeeds
        var inside = await ApiClient.SignInWithEnrolmentAsync(R6.Host(fx), o.Org.Code, email, fx.Password, new Dictionary<string, string> { [R6.RemoteIpHeader] = Inside });
        Assert.True(inside.HasSession);
        // a deactivated range no longer restricts
        var rangeId = (string)(await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/users/{id}/ip-ranges")))[0]!["id"]!;
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.PostAsync($"/api/v1/ip-ranges/{rangeId}/deactivate", null));
        Assert.Equal(HttpStatusCode.OK, (await PasswordStepAsync(fx, o.Org.Code, email, Outside)).StatusCode);
        // invalid ranges are refused
        Assert.NotNull((await R4Assets.ProblemAsync(await admin.PostAsync($"/api/v1/users/{id}/ip-ranges", new { range = "10.0.0.5/33" }), (HttpStatusCode)422))["errors"]!["range"]);
        Assert.NotNull((await R4Assets.ProblemAsync(await admin.PostAsync($"/api/v1/users/{id}/ip-ranges", new { range = "" }), (HttpStatusCode)422))["errors"]!["range"]);
        var tech = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PostAsync($"/api/v1/users/{id}/ip-ranges", new { range = "203.0.113.0/24" }));
    }

    [Fact] // PLT-19 AC4: a team with an allow-list: a member signing in from inside succeeds, from outside is refused; a non-member is unaffected
    public async Task PLT19_AC4_GivenTeamAllowList_WhenMemberSignsInInsideAndOutside_ThenInsideSucceedsOutsideRefused()
    {
        var o = await R2.OrgAsync(fx, "r6-ip");
        var admin = await fx.AdminAsync(o);
        var (member, memberEmail) = await UserAsync(o, "Max Member", BaselineRoles.Technician);
        var (_, outsiderEmail) = await UserAsync(o, "Nia Nonmember", BaselineRoles.Technician);
        var team = Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/teams", new { name = "Gate crew " + Guid.NewGuid().ToString("N")[..4], siteId = o.Org.SiteId })))["id"]!);
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/teams/{team}/members", new { userId = member }));
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/teams/{team}/ip-ranges", new { range = "203.0.113.0/24" }));

        Assert.Equal(HttpStatusCode.OK, (await PasswordStepAsync(fx, o.Org.Code, memberEmail, Inside)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordStepAsync(fx, o.Org.Code, memberEmail, Outside)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PasswordStepAsync(fx, o.Org.Code, outsiderEmail, Outside)).StatusCode);
        var detail = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/teams/{team}"));
        Assert.Equal("203.0.113.0/24", (string)detail["ipRanges"]![0]!["range"]!);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'ip_allow.added' AND entity_id = @t", ("t", team)));
    }

    [Fact] // PLT-19 AC6: an admin saving a range that excludes their own address is warned; confirming saves it; the last administrator is refused outright (break-glass is the only way back)
    public async Task PLT19_AC6_GivenRangeExcludingOwnAddress_WhenSaved_ThenWarningAndLastAdminNeverLockedOut()
    {
        // an organization with two administrators: warned, then saved on confirmation
        var o = await R2.OrgAsync(fx, "r6-ip-admins");
        var (adminId, adminEmail) = await UserAsync(o, "Ivy Ipadmin", BaselineRoles.Administrator);
        var admin = await ApiClient.SignInWithEnrolmentAsync(R6.Host(fx), o.Org.Code, adminEmail, fx.Password, new Dictionary<string, string> { [R6.RemoteIpHeader] = Outside });
        var warned = await admin.PostAsync($"/api/v1/users/{adminId}/ip-ranges", new { range = "203.0.113.0/24" });
        var problem = await R4Assets.ProblemAsync(warned, HttpStatusCode.Conflict);
        Assert.Contains(Outside, (string)problem["detail"]!, StringComparison.Ordinal);
        Assert.Empty(await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/users/{adminId}/ip-ranges")));
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{adminId}/ip-ranges", new { range = "203.0.113.0/24", confirmOwnLockout = true }));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'ip_allow.added' AND entity_id = @u AND (new_value->>'own_lockout_confirmed')::boolean", ("u", adminId)));
        // a range that includes the current address needs no confirmation
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{adminId}/ip-ranges", new { range = "198.51.100.0/24" }));
        // the break-glass path on the server clears the administrator's ranges (audited); sign-in from anywhere works again
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordStepAsync(fx, o.Org.Code, adminEmail, "192.0.2.50")).StatusCode);
        await Wrenchwell.Hosting.BreakGlass.RunAsync(fx.Services, ["break-glass-unlock", "--org", o.Org.Code, "--email", adminEmail, "--reason", "Allow-list typo locked out the admin; ticket IT-5150", "--clear-ip-allow"]);
        Assert.Equal(HttpStatusCode.OK, (await PasswordStepAsync(fx, o.Org.Code, adminEmail, "192.0.2.50")).StatusCode);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.break_glass_unlock_ip_allow' AND entity_id = @u AND reason LIKE '%IT-5150%'", ("u", adminId)));

        // an organization whose only administrator tries to lock themselves out: refused even when confirmed
        var solo = await fx.SeedOrgAsync("qa-r6-solo-" + Guid.NewGuid().ToString("N")[..6], "Solo Admin Facilities");
        var soloAdmin = await ApiClient.SignInWithEnrolmentAsync(R6.Host(fx), solo.Code, solo.AdminEmail, fx.Password, new Dictionary<string, string> { [R6.RemoteIpHeader] = Outside });
        var refused = await soloAdmin.PostAsync($"/api/v1/users/{solo.AdminId}/ip-ranges", new { range = "203.0.113.0/24", confirmOwnLockout = true });
        Assert.Contains("last administrator", (string)(await R4Assets.ProblemAsync(refused, HttpStatusCode.Conflict))["detail"]!, StringComparison.Ordinal);
        Assert.Equal(0L, await fx.CountAsync(solo.OrgId, "SELECT count(*) FROM app.ip_allow_entry"));
        // and through a team the administrator belongs to, the same protection applies
        var team = Guid.Parse((string)(await R3.CreatedJsonAsync(await soloAdmin.PostAsync("/api/v1/teams", new { name = "Office", siteId = solo.SiteId })))["id"]!);
        await R2.OkJsonAsync(await soloAdmin.PostAsync($"/api/v1/teams/{team}/members", new { userId = solo.AdminId }));
        await R4Assets.ProblemAsync(await soloAdmin.PostAsync($"/api/v1/teams/{team}/ip-ranges", new { range = "203.0.113.0/24", confirmOwnLockout = true }), HttpStatusCode.Conflict);
    }

    [Fact] // PLT-19 AC2: a changed idle timeout applies to new sessions (the change-log entry is asserted in SettingsTests.PLT45_AC2)
    public async Task PLT19_AC2_GivenIdleTimeoutChanged_WhenNewSessionStarts_ThenNewValueApplies()
    {
        var o = await R2.OrgAsync(fx, "r6-sess");
        var admin = await fx.AdminAsync(o);
        var s = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/settings"));
        var p = s["policy"]!;
        var newIdle = 11;
        await R2.OkJsonAsync(await admin.PutAsync("/api/v1/settings/policy", new
        {
            passwordMinLength = (int)p["passwordMinLength"]!, passwordHistoryDepth = (int)p["passwordHistoryDepth"]!, passwordAgingDays = (int?)p["passwordAgingDays"],
            lockoutThreshold = (int)p["lockoutThreshold"]!, lockoutMinutes = (int)p["lockoutMinutes"]!, sessionIdleMinutes = newIdle,
            sessionAbsoluteMinutes = (int)p["sessionAbsoluteMinutes"]!, rowVersion = (int)s["rowVersion"]!, note = "Shorter idle timeout",
        }));
        var (id, email) = await UserAsync(o, "Nell Newsession", BaselineRoles.Technician);
        await fx.SessionAsync(o.Org.Code, email);
        var minutes = await fx.CountAsync(o.Org.OrgId, "SELECT round(extract(epoch FROM idle_expires_at - started_at) / 60)::bigint FROM app.session WHERE user_id = @u ORDER BY started_at DESC LIMIT 1", ("u", id));
        Assert.Equal((long)newIdle, minutes);
        Assert.True(await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'configuration.updated' AND reason = 'Shorter idle timeout'") >= 1);
    }

    [Fact] // PLT-19 AC5: a role with a shorter override gives its members the shorter limit; a session past its absolute limit ends on the next request
    public async Task PLT19_AC5_GivenRoleWithShorterOverride_WhenSessionReachesIt_ThenShorterLimitApplies()
    {
        var o = await R2.OrgAsync(fx, "r6-sess");
        var admin = await fx.AdminAsync(o);
        var role = Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/roles", new
        {
            name = "Kiosk viewer " + Guid.NewGuid().ToString("N")[..4], description = "Short sessions", sessionTimeoutOverrideMinutes = 3, permissions = new[] { "assets.view" }, rowVersion = (int?)null,
        })))["id"]!);
        var email = $"kiosk.{Guid.NewGuid():N}"[..20] + $"@{o.Org.Code}.test";
        var id = await fx.CreateUserWithRoleAsync(o.Org.OrgId, "Kim Kiosk", email, role);
        var client = await fx.SessionAsync(o.Org.Code, email);
        var minutes = await fx.CountAsync(o.Org.OrgId, "SELECT round(extract(epoch FROM idle_expires_at - started_at) / 60)::bigint FROM app.session WHERE user_id = @u AND ended_at IS NULL", ("u", id));
        Assert.Equal(3L, minutes);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        // the limit is reached: the next request is unauthenticated and the session is recorded as timed out
        await fx.AsAppAsync(o.Org.OrgId, c => Sql.ExecAsync(c,
            "UPDATE app.session SET idle_expires_at = now() - interval '1 second', last_activity_at = now() - interval '4 minutes', started_at = now() - interval '5 minutes', row_version = row_version + 1 WHERE user_id = @u AND ended_at IS NULL", ("u", id)), commit: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal("timed_out", await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT ended_reason FROM app.session WHERE user_id = @u ORDER BY started_at DESC LIMIT 1", ("u", id))));
    }
}
