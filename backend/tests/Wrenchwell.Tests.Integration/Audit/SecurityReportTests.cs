using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Audit;

/// <summary>PLT-26 security event report (round R2). Counting tests use a throwaway organization so counts are exact.</summary>
public sealed class SecurityReportTests(TestDatabase fx)
{
    private const string GenericFailure = "We could not sign you in with those details. Check them and try again.";

    private static Task<JsonObject> Ok(HttpResponseMessage res) => R2.OkJsonAsync(res);

    private static int Count(JsonObject report, string kind) => (int)report["countsByKind"]![kind]!;

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// PLT-26 AC1/AC2: a failed sign-in, an unknown-email sign-in, a permission denial and a role change appear in
    /// GET /audit/security for a 3-day period with the right counts by kind and by day; a period with none returns zeros.
    /// </summary>
    [Fact]
    public async Task PLT26_AC1_AC2_GivenSecurityEvents_WhenReportingThreeDays_ThenCountsByKindAndDay()
    {
        var o = await R2.OrgAsync(fx, "sec-report");
        var admin = await fx.AdminAsync(o);
        var tech = await fx.TechAsync(o);
        var today = DateOnly.Parse((string)(await Ok(await admin.GetAsync("/api/v1/audit/security")))["to"]!, System.Globalization.CultureInfo.InvariantCulture);
        var period = $"/api/v1/audit/security?from={Iso(today.AddDays(-2))}&to={Iso(today)}";
        var before = await Ok(await admin.GetAsync(period));

        var anon = new ApiClient(fx.Api);
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email = o.Org.TechEmail, password = fx.Password + "-wrong" }));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email = "nobody@" + o.Org.Code + ".test", password = fx.Password }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.GetAsync("/api/v1/audit/events"));
        var auditorRole = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Auditor);
        await R2.AssertStatusAsync(HttpStatusCode.OK, await admin.PostAsync($"/api/v1/users/{o.Org.TechId}/role-assignments", new { roleId = auditorRole, allSites = true, siteIds = (Guid[]?)null, reason = "QA role change" }));

        var after = await Ok(await admin.GetAsync(period));
        Assert.Equal(Count(before, "failed_sign_in") + 2, Count(after, "failed_sign_in"));
        Assert.Equal(Count(before, "permission_denied") + 1, Count(after, "permission_denied"));
        Assert.Equal(Count(before, "admin_change") + 1, Count(after, "admin_change"));
        Assert.Equal(Count(before, "lockout"), Count(after, "lockout"));

        // by day: every event of this new organization is today, so the one day row equals the totals
        var day = Assert.Single(after["days"]!.AsArray())!;
        Assert.Equal(Iso(today), (string?)day["day"]);
        Assert.Equal(Count(after, "failed_sign_in"), (int)day["failedSignIn"]!);
        Assert.Equal(Count(after, "permission_denied"), (int)day["permissionDenied"]!);
        Assert.Equal(Count(after, "admin_change"), (int)day["adminChange"]!);
        Assert.Contains(after["events"]!.AsArray(), e => (string?)e!["action"] == "role_assignment.granted");

        // kind filter narrows the events
        var denied = await Ok(await admin.GetAsync(period + "&kind=permission_denied"));
        Assert.All(denied["events"]!.AsArray(), e => Assert.Equal("security.access_denied", (string?)e!["action"]));

        // a period with no events (before the organization existed) returns zero counts and no days
        var empty = await Ok(await admin.GetAsync($"/api/v1/audit/security?from={Iso(today.AddDays(-30))}&to={Iso(today.AddDays(-28))}"));
        foreach (var kind in new[] { "failed_sign_in", "permission_denied", "lockout", "admin_change" }) Assert.Equal(0, Count(empty, kind));
        Assert.Empty(empty["days"]!.AsArray());
        Assert.Empty(empty["events"]!.AsArray());
    }

    [Fact] // PLT-26 AC4: POST /audit/security/export returns the CSV and writes an export.security_report audit event
    public async Task PLT26_AC4_GivenSecurityExport_WhenRequested_ThenCsvAndAuditEvent()
    {
        var o = await R2.OrgAsync(fx, "sec-export"); // own org: AC1 grants the sec-report technician the Auditor role (order dependence, R3)
        var admin = await fx.AdminAsync(o);
        var today = DateOnly.Parse((string)(await Ok(await admin.GetAsync("/api/v1/audit/security")))["to"]!, System.Globalization.CultureInfo.InvariantCulture);
        var res = await admin.PostAsync($"/api/v1/audit/security/export?from={Iso(today.AddDays(-2))}&to={Iso(today)}", null);
        await R2.AssertStatusAsync(HttpStatusCode.OK, res);
        Assert.Equal("text/csv", res.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("day,failed_sign_in,permission_denied,lockout,admin_change", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var rows = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT actor_id, entity_type FROM audit.audit_event WHERE action = 'export.security_report'"));
        Assert.Contains($"{o.Org.AdminId}|security_report", rows);

        // negative: a Technician cannot export the report
        var tech = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PostAsync($"/api/v1/audit/security/export?from={Iso(today)}&to={Iso(today)}", null));
    }

    [Fact] // PLT-26 AC5: B's security events never appear in A's report (control: B's own report counts them)
    public async Task PLT26_AC5_GivenOrgBSecurityEvents_WhenOrgAReports_ThenNoneAppear()
    {
        var a = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var b = await fx.SessionAsync(fx.Bravo.Code, fx.Bravo.AdminEmail);
        var aBefore = await Ok(await a.GetAsync("/api/v1/audit/security"));
        var bBefore = await Ok(await b.GetAsync("/api/v1/audit/security"));

        var anon = new ApiClient(fx.Api);
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync("/api/v1/auth/sign-in", new { organization = fx.Bravo.Code, email = "nobody-sec@qa-bravo.test", password = fx.Password }));

        var aAfter = await Ok(await a.GetAsync("/api/v1/audit/security"));
        var bAfter = await Ok(await b.GetAsync("/api/v1/audit/security"));
        Assert.Equal(Count(aBefore, "failed_sign_in"), Count(aAfter, "failed_sign_in"));
        Assert.Equal(Count(bBefore, "failed_sign_in") + 1, Count(bAfter, "failed_sign_in"));

        var bIds = (await fx.AsAppAsync(fx.Bravo.OrgId, c => Sql.RowsAsync(c, "SELECT id FROM audit.audit_event"))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.NotEmpty(bIds);
        Assert.DoesNotContain(aAfter["events"]!.AsArray(), e => bIds.Contains((string)e!["id"]!));
    }

    /// <summary>PLT-26 AC6: an unknown-email sign-in is logged as a failed sign-in without revealing existence: same response as a wrong password, no email stored.</summary>
    [Fact]
    public async Task PLT26_AC6_GivenUnknownEmail_WhenSigningIn_ThenLoggedWithSameResponseAsWrongPassword()
    {
        var o = await R2.OrgAsync(fx, "sec-unknown");
        var org = o.Org.OrgId;
        var probe = $"ghost-{Guid.NewGuid():N}@{o.Org.Code}.test";
        var before = await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT coalesce(max(seq), 0) FROM audit.audit_event"));
        var anon = new ApiClient(fx.Api);
        var wrong = await anon.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email = o.Org.TechEmail, password = fx.Password + "-wrong" });
        var unknown = await anon.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email = probe, password = fx.Password });

        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(wrong.StatusCode, unknown.StatusCode);
        var wrongBody = await ApiClient.JsonAsync(wrong);
        Assert.Equal(GenericFailure, (string?)wrongBody["detail"]);
        Assert.Equal(wrongBody.ToJsonString(), (await ApiClient.JsonAsync(unknown)).ToJsonString());

        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT action, entity_type, coalesce(new_value::text, '') FROM audit.audit_event WHERE seq > @s ORDER BY seq", ("s", before)));
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.StartsWith("security.sign_in_failed|", r, StringComparison.Ordinal));
        Assert.Contains(rows, r => r.StartsWith("security.sign_in_failed|sign_in|", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, r => r.Contains(probe, StringComparison.OrdinalIgnoreCase) || r.Contains("ghost-", StringComparison.Ordinal));
    }
}
