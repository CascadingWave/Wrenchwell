using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Operator;

/// <summary>
/// PLT-43 operator realm and the tenant-data boundary through the real API pipeline (in process, no ports): MFA required,
/// separate realm, deactivation not deletion, installed-mode switch, staff and operator sessions refused on each
/// other's routes, and no operator route returning tenant business content.
/// </summary>
public sealed class OperatorRealmTests(TestDatabase fx)
{
    private const string Generic = "We could not sign you in with those details. Check them and try again.";

    private static Task<JsonObject> Ok(HttpResponseMessage res) => R2.OkJsonAsync(res);

    [Fact] // PLT-43 AC5: an operator with no second factor gets no session; operator routes stay closed until the factor is verified
    public async Task PLT43_AC5_GivenOperatorWithoutFactor_WhenSigningIn_ThenRefusedUntilEnrolled()
    {
        var password = Ops.NewPassword();
        var id = await fx.CreateBootstrapAsync("ac5.operator@ops.test", "Ana Five", password);
        var client = new ApiClient(fx.Api);
        var body = await Ok(await client.PostAsync("/api/v1/operator/auth/sign-in", new { email = "ac5.operator@ops.test", password }));
        Assert.Equal("mfa_enrolment_required", (string?)body["status"]);
        Assert.False(client.HasCookie("ww_operator"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await client.GetAsync("/api/v1/operator/tenants"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await client.GetAsync("/api/v1/operator/auth/me"));

        // a ticket is not a session and cannot be replayed as a different step
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await client.PostAsync("/api/v1/operator/auth/mfa/verify", new { ticket = (string)body["ticket"]!, code = "000000" }));

        var session = await Ops.SignInWithEnrolmentAsync(fx.Api, "ac5.operator@ops.test", password, id);
        var me = await Ok(await session.Client.GetAsync("/api/v1/operator/auth/me"));
        Assert.Equal("console_administrator", (string?)me["role"]);
        Assert.Single(await fx.ActionLogAsync("operator.mfa_enrolled"), r => r.StartsWith(id.ToString(), StringComparison.Ordinal));
    }

    [Fact] // PLT-43 AC5 negative: wrong password and unknown email give the same generic 401; lockout after the threshold is a 423
    public async Task PLT43_AC5_GivenWrongCredentials_WhenSigningIn_ThenGenericFailureThenLockout()
    {
        var password = Ops.NewPassword();
        await fx.CreateBootstrapAsync("lock.operator@ops.test", "Lou Lock", password);
        var client = new ApiClient(fx.Api);
        var unknown = await client.PostAsync("/api/v1/operator/auth/sign-in", new { email = "nobody@ops.test", password });
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(Generic, (string?)(await ApiClient.JsonAsync(unknown))["detail"]);
        for (var i = 0; i < 4; i++)
        {
            var wrong = await client.PostAsync("/api/v1/operator/auth/sign-in", new { email = "lock.operator@ops.test", password = "wrong-" + password });
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
            Assert.Equal(Generic, (string?)(await ApiClient.JsonAsync(wrong))["detail"]);
        }

        var locked = await client.PostAsync("/api/v1/operator/auth/sign-in", new { email = "lock.operator@ops.test", password = "wrong-" + password });
        Assert.Equal((HttpStatusCode)423, locked.StatusCode);
        // even the right password is refused while locked
        Assert.Equal((HttpStatusCode)423, (await client.PostAsync("/api/v1/operator/auth/sign-in", new { email = "lock.operator@ops.test", password })).StatusCode);
        // missing fields: same generic refusal, no detail about which field
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/v1/operator/auth/sign-in", new { email = "", password = "" })).StatusCode);
    }

    [Fact] // PLT-43 AC6: tenant credentials do not sign in to the operator console; operators never appear in a tenant's user list
    public async Task PLT43_AC6_GivenTenantUser_WhenSigningInToOperator_ThenFailedAndOperatorsNotInTenantList()
    {
        var op = await fx.AdminAsync();
        var res = await new ApiClient(fx.Api).PostAsync("/api/v1/operator/auth/sign-in", new { email = fx.Alpha.AdminEmail, password = fx.Password });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);

        // and the reverse: an operator's credentials do not sign in to an organization
        var staffTry = await new ApiClient(fx.Api).PostAsync("/api/v1/auth/sign-in", new { organization = fx.Alpha.Code, email = op.Email, password = op.Password });
        Assert.Equal(HttpStatusCode.Unauthorized, staffTry.StatusCode);

        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var users = await Ok(await admin.GetAsync("/api/v1/users?pageSize=200"));
        var emails = users["items"]!.AsArray().Select(u => (string?)u!["email"]).ToList();
        Assert.Contains(fx.Alpha.AdminEmail, emails); // control: the list is real
        Assert.DoesNotContain(emails, e => e!.EndsWith("@ops.test", StringComparison.Ordinal));
    }

    [Fact] // PLT-43 boundary: a staff session cannot call operator routes (401, nothing created)
    public async Task PLT43_GivenStaffSession_WhenCallingOperatorRoutes_ThenRefused()
    {
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await admin.GetAsync("/api/v1/operator/tenants"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await admin.GetAsync($"/api/v1/operator/tenants/{fx.Alpha.OrgId}"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await admin.PostAsync($"/api/v1/operator/tenants/{fx.Alpha.OrgId}/suspend", new { reason = "x", rowVersion = 1 }));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await admin.GetAsync("/api/v1/operator/accounts"));
        await using var conn = await fx.OpenAsync(DbRole.Operator);
        Assert.Equal("active", await Sql.ScalarAsync<string>(conn, "SELECT status FROM platform.organization WHERE id = @o", ("o", fx.Alpha.OrgId)));
    }

    /// <summary>
    /// PLT-43 AC3 (and PLT-47 AC5): an operator session sent to EVERY staff API route of the host (enumerated, not
    /// hand-picked) is refused with 403 and each refusal is written to the operator action log. Control: the same
    /// operator reaches its own routes.
    /// </summary>
    [Fact]
    public async Task PLT43_AC3_GivenOperatorSession_WhenCallingEveryStaffRoute_Then403AndLogged()
    {
        var op = await fx.AdminAsync();
        await R2.AssertStatusAsync(HttpStatusCode.OK, await op.Client.GetAsync("/api/v1/operator/tenants")); // control
        var endpoints = fx.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/v1/", StringComparison.Ordinal)
                && !e.RoutePattern.RawText.StartsWith("/api/v1/operator", StringComparison.Ordinal)
                && !e.RoutePattern.RawText.StartsWith("/api/v1/auth", StringComparison.Ordinal))
            .ToList();
        Assert.True(endpoints.Count >= 40, $"expected the staff API surface, found {endpoints.Count}");
        var before = (await fx.ActionLogAsync("tenant_data.denied")).Count;
        var calls = 0;
        foreach (var e in endpoints)
        {
            var path = System.Text.RegularExpressions.Regex.Replace(e.RoutePattern.RawText!, "{[^}]+}", fx.Alpha.AdminId.ToString());
            foreach (var method in e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? ["GET"])
            {
                var res = await op.Client.SendAsync(new HttpMethod(method), path, method == "GET" ? null : new { });
                Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"{method} {path}: expected 403, got {(int)res.StatusCode}");
                Assert.DoesNotContain(fx.Alpha.AdminEmail, await res.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
                calls++;
            }
        }

        Assert.Equal(before + calls, (await fx.ActionLogAsync("tenant_data.denied")).Count);
    }

    /// <summary>
    /// PLT-43 AC3 API-level proof: every operator GET route, called by a signed-in operator against an organization with
    /// users, a site and audit rows, returns registry, counts and statuses only: no user name, email, site name or id of
    /// any tenant record appears in any response.
    /// </summary>
    [Fact]
    public async Task PLT43_AC3_GivenOperatorRoutes_WhenReadingAnOrganization_ThenNoTenantRowsReturned()
    {
        var op = await fx.AdminAsync();
        var org = fx.Alpha;
        await R2.AssertStatusAsync(HttpStatusCode.OK, await op.Client.PostAsync($"/api/v1/operator/tenants/{org.OrgId}/usage/refresh", null));
        var paths = new[]
        {
            "/api/v1/operator/tenants", $"/api/v1/operator/tenants?search={org.Code}", $"/api/v1/operator/tenants/{org.OrgId}", $"/api/v1/operator/tenants/{org.OrgId}/usage",
            $"/api/v1/operator/tenants/{org.OrgId}/limits", $"/api/v1/operator/tenants/{org.OrgId}/events", $"/api/v1/operator/tenants/{org.OrgId}/grants",
            $"/api/v1/operator/tenants/{org.OrgId}/backups", "/api/v1/operator/operations", "/api/v1/operator/accounts", "/api/v1/operator/templates", "/api/v1/operator/auth/me",
        };
        var forbidden = new[] { org.AdminEmail, org.TechEmail, "Ada Admin", "Theo Tech", "Main Plant", org.AdminId.ToString(), org.TechId.ToString(), org.SiteId.ToString(), "Wrenchwell system" };
        foreach (var p in paths)
        {
            var res = await op.Client.GetAsync(p);
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"{p}: {(int)res.StatusCode} {text}");
            foreach (var f in forbidden) Assert.DoesNotContain(f, text, StringComparison.OrdinalIgnoreCase);
        }

        // control: the registry and counters themselves are there (numbers, not content)
        var list = await Ok(await op.Client.GetAsync($"/api/v1/operator/tenants/{org.OrgId}/usage"));
        var users = list["counters"]!.AsArray().Single(c => (string?)c!["metric"] == "users")!;
        Assert.True((long)users["value"]! >= 2);
        // a tenant record id addressed through an operator route is simply not found
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await op.Client.GetAsync($"/api/v1/operator/tenants/{org.AdminId}"));
    }

    [Fact] // PLT-43 AC7: a deactivated operator cannot sign in and the account is kept; no self-deactivation; a non-administrator cannot manage operators
    public async Task PLT43_AC7_GivenDeactivatedOperator_WhenSigningIn_ThenRefusedAndKept()
    {
        var admin = await fx.AdminAsync();
        var created = await Ok(await admin.Client.PostAsync("/api/v1/operator/accounts", new { name = "Dee Deactivated", email = "dee.operator@ops.test", role = "support" }));
        var id = Guid.Parse((string)created["id"]!);
        var setup = (string)created["setupPath"]!;
        Assert.True(setup.StartsWith("/operator/sign-in?setup=", StringComparison.Ordinal) || setup.StartsWith("/operator/sign-in#setup=", StringComparison.Ordinal), setup);
        var token = LinkTokens.Of(setup);
        var password = Ops.NewPassword();
        await R2.AssertStatusAsync((HttpStatusCode)422, await new ApiClient(fx.Api).PostAsync($"/api/v1/operator/auth/setup/{token}", new { password = "short" }));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await new ApiClient(fx.Api).PostAsync($"/api/v1/operator/auth/setup/{token}", new { password }));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await new ApiClient(fx.Api).PostAsync($"/api/v1/operator/auth/setup/{token}", new { password })); // one-time
        var dee = await Ops.SignInWithEnrolmentAsync(fx.Api, "dee.operator@ops.test", password, id);

        // a support operator reads but cannot manage operators
        await R2.AssertStatusAsync(HttpStatusCode.OK, await dee.Client.GetAsync("/api/v1/operator/accounts"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await dee.Client.PostAsync("/api/v1/operator/accounts", new { name = "X", email = "x.operator@ops.test", role = "support" }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await dee.Client.PostAsync($"/api/v1/operator/accounts/{admin.OperatorId}/deactivate", new { reason = "no" }));
        // the administrator cannot deactivate themselves
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.Client.PostAsync($"/api/v1/operator/accounts/{admin.OperatorId}/deactivate", new { reason = "self" }));
        // duplicate email refused
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.Client.PostAsync("/api/v1/operator/accounts", new { name = "Dup", email = "DEE.operator@ops.test", role = "support" }));
        // missing fields refused by field
        var invalid = await admin.Client.PostAsync("/api/v1/operator/accounts", new { name = "", email = "not-an-email", role = "root" });
        Assert.Equal((HttpStatusCode)422, invalid.StatusCode);
        var errors = (await ApiClient.JsonAsync(invalid))["errors"]!.AsObject();
        Assert.True(errors.ContainsKey("name") && errors.ContainsKey("email") && errors.ContainsKey("role"));

        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.Client.PostAsync($"/api/v1/operator/accounts/{id}/deactivate", new { reason = "Left the team" }));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await dee.Client.GetAsync("/api/v1/operator/tenants")); // session ended
        var again = await new ApiClient(fx.Api).PostAsync("/api/v1/operator/auth/sign-in", new { email = "dee.operator@ops.test", password });
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        var kept = await Ok(await admin.Client.GetAsync($"/api/v1/operator/accounts/{id}"));
        Assert.Equal("deactivated", (string?)kept["status"]);
        await using var conn = await fx.OpenAsync(DbRole.Operator);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM platform.operator WHERE id = @i", ("i", id)));
        Assert.Equal("42501", (await Sql.RaisesAsync(conn, "DELETE FROM platform.operator WHERE id = @i", ("i", id))).SqlState); // no delete path for ww_operator
    }

    [Fact] // PLT-43 AC5 (MFA reset by another administrator): factors voided, sessions end, enrolment at next sign-in; self reset refused
    public async Task PLT43_AC5_GivenMfaReset_WhenTheOperatorSignsInAgain_ThenEnrolmentRequired()
    {
        var admin = await fx.AdminAsync();
        var password = Ops.NewPassword();
        var id = await fx.CreateBootstrapAsync("reset.operator@ops.test", "Rita Reset", password);
        var rita = await Ops.SignInWithEnrolmentAsync(fx.Api, "reset.operator@ops.test", password, id);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.Client.PostAsync($"/api/v1/operator/accounts/{admin.OperatorId}/mfa-reset", new { reason = "self" }));
        await R2.AssertStatusAsync((HttpStatusCode)422, await admin.Client.PostAsync($"/api/v1/operator/accounts/{id}/mfa-reset", new { reason = " " }));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.Client.PostAsync($"/api/v1/operator/accounts/{id}/mfa-reset", new { reason = "Lost phone" }));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await rita.Client.GetAsync("/api/v1/operator/auth/me"));
        var body = await Ok(await new ApiClient(fx.Api).PostAsync("/api/v1/operator/auth/sign-in", new { email = "reset.operator@ops.test", password }));
        Assert.Equal("mfa_enrolment_required", (string?)body["status"]);
        var detail = await Ok(await admin.Client.GetAsync($"/api/v1/operator/accounts/{id}"));
        Assert.False((bool)detail["mfaEnrolled"]!);
    }

    [Fact] // PLT-43 AC8: installed mode - console routes disabled by configuration; or limited to bootstrap operators
    public async Task PLT43_AC8_GivenInstalledModeConfiguration_WhenConsoleRequested_ThenDisabledOrBootstrapOnly()
    {
        await using (var disabled = fx.Api.WithWebHostBuilder(b => b.UseSetting("Operator:Enabled", "false")))
        {
            var res = await new ApiClient(disabled).PostAsync("/api/v1/operator/auth/sign-in", new { email = "olga.operator@ops.test", password = "x" });
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await new ApiClient(disabled).GetAsync("/api/v1/operator/tenants")).StatusCode);
        }

        var admin = await fx.AdminAsync();
        var created = await Ok(await admin.Client.PostAsync("/api/v1/operator/accounts", new { name = "Con Sole", email = "console.made@ops.test", role = "console_administrator" }));
        var token = LinkTokens.Of((string)created["setupPath"]!);
        var password = Ops.NewPassword();
        await R2.AssertStatusAsync(HttpStatusCode.OK, await new ApiClient(fx.Api).PostAsync($"/api/v1/operator/auth/setup/{token}", new { password }));
        await using var bootstrapOnly = fx.Api.WithWebHostBuilder(b => b.UseSetting("Operator:BootstrapOnly", "true"));
        var refused = await new ApiClient(bootstrapOnly).PostAsync("/api/v1/operator/auth/sign-in", new { email = "console.made@ops.test", password });
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        // control: the same account signs in when the console is not limited; the bootstrap operator signs in when it is
        Assert.Equal(HttpStatusCode.OK, (await new ApiClient(fx.Api).PostAsync("/api/v1/operator/auth/sign-in", new { email = "console.made@ops.test", password })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await new ApiClient(bootstrapOnly).PostAsync("/api/v1/operator/auth/sign-in", new { email = admin.Email, password = admin.Password })).StatusCode);
    }

    [Fact] // PLT-43 AC2: suspend mid-session - users cannot sign in, sessions end on the next request, background work pauses, data intact; reactivation restores sign-in
    public async Task PLT43_AC2_GivenActiveSessions_WhenSuspended_ThenSignInRefusedSessionsEndWorkPausesDataIntact()
    {
        var op = await fx.AdminAsync();
        var o = await R2.OrgAsync(fx, "op-suspend");
        var org = o.Org.OrgId;
        var admin = await fx.AdminAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.OK, await admin.GetAsync("/api/v1/auth/me"));
        var usersBefore = await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.app_user"));
        var auditBefore = await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event"));

        await R2.AssertStatusAsync((HttpStatusCode)422, await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/suspend", new { reason = "", rowVersion = await Ops.RowVersionAsync(op, org) }));
        await R2.AssertStatusAsync((HttpStatusCode)412, await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/suspend", new { reason = "Payment review", rowVersion = 999 }));
        var suspended = await Ok(await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/suspend", new { reason = "Payment review", rowVersion = await Ops.RowVersionAsync(op, org) }));
        Assert.Equal("suspended", (string?)suspended["status"]);

        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await admin.GetAsync("/api/v1/auth/me")); // the session ends on the next request
        var signIn = await new ApiClient(fx.Api).PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email = o.Org.TechEmail, password = fx.Password });
        Assert.Equal(HttpStatusCode.Forbidden, signIn.StatusCode);
        Assert.Equal("org_inactive", (string?)(await ApiClient.JsonAsync(signIn))["status"]);
        await using (var scope = fx.Services.CreateAsyncScope())
        {
            Assert.DoesNotContain(org, await scope.ServiceProvider.GetRequiredService<OrganizationJobs>().ActiveOrganizationsAsync(default)); // background work pauses
        }

        Assert.Equal(usersBefore, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.app_user")));
        Assert.Equal(0L, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.session WHERE ended_at IS NULL")));
        Assert.True(await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event")) > auditBefore); // organization.suspended in the tenant trail

        var reactivated = await Ok(await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/reactivate", new { reason = "Review complete", rowVersion = await Ops.RowVersionAsync(op, org) }));
        Assert.Equal("active", (string?)reactivated["status"]);
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await admin.GetAsync("/api/v1/auth/me")); // the old session stays ended
        var tech = await ApiClient.SignInWithEnrolmentAsync(fx.Api, o.Org.Code, o.Org.TechEmail, fx.Password); // sign-in works again
        await R2.AssertStatusAsync(HttpStatusCode.OK, await tech.GetAsync("/api/v1/auth/me"));

        var events = await fx.LifecycleAsync(org);
        Assert.Equal(["suspended|Payment review||", "reactivated|Review complete||"], events);
        Assert.Single(await fx.ActionLogAsync("tenant.suspended", org));
    }

    /// <summary>PLT-43 AC1: the list shows name, code, status, user count, site count and storage; each lifecycle step is a logged event.</summary>
    [Fact]
    public async Task PLT43_AC1_GivenOperator_WhenListing_ThenRegistryAndCountsWithStatus()
    {
        var op = await fx.AdminAsync();
        await R2.AssertStatusAsync(HttpStatusCode.OK, await op.Client.PostAsync($"/api/v1/operator/tenants/{fx.Bravo.OrgId}/usage/refresh", null));
        var list = await R2.OkArrayAsync(await op.Client.GetAsync("/api/v1/operator/tenants"));
        var bravo = list.Single(t => (string?)t!["id"] == fx.Bravo.OrgId.ToString())!;
        Assert.Equal(fx.Bravo.Name, (string?)bravo["name"]);
        Assert.Equal(fx.Bravo.Code, (string?)bravo["code"]);
        Assert.Equal("active", (string?)bravo["status"]);
        Assert.True((long)bravo["users"]! >= 2);
        Assert.Equal(1L, (long)bravo["sites"]!);
        Assert.NotNull(bravo["storageBytes"]);
        var filtered = await R2.OkArrayAsync(await op.Client.GetAsync("/api/v1/operator/tenants?status=offboarded&search=zzz-none"));
        Assert.Empty(filtered);
    }
}
