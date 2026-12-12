using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Hosting;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// R1 carry-over items closed in round R4 (integrator): reactivation (PLT-15 AC5), effective access as of a date
/// (PLT-16 AC6), administrator alert on lockout (PLT-13 AC4), break-glass unlock (PLT-13 AC5) and the reporting views
/// under RLS (PLT-10 AC4).
/// </summary>
public sealed class CarryOverR4Tests(TestDatabase fx)
{
    private static async Task<JsonObject> Ok(HttpResponseMessage r) => await R2.OkJsonAsync(r);

    private async Task<HttpStatusCode> SignInStatusAsync(string org, string email, string password)
    {
        var c = new ApiClient(fx.Api);
        await c.GetAsync("/api/v1/auth/organization?org=" + org); // XSRF cookie
        return (await c.PostAsync("/api/v1/auth/sign-in", new { organization = org, email, password })).StatusCode;
    }

    private async Task LockAsync(string org, string email)
    {
        for (var i = 0; i < 12; i++)
        {
            if (await SignInStatusAsync(org, email, "wrong-password-" + i) == (HttpStatusCode)423) return;
        }

        throw new Xunit.Sdk.XunitException("the account never locked");
    }

    [Fact] // PLT-15 AC5: a deactivated user is reactivated with a reason; sign-in works again; the event is audited; same permanent id
    public async Task PLT15_AC5_GivenDeactivatedUser_WhenReactivated_ThenSignsInAgainAndAudited()
    {
        var o = await R2.OrgAsync(fx, "reactivate");
        var admin = await fx.AdminAsync(o);
        var u = await Ok(await admin.GetAsync($"/api/v1/users/{o.Org.TechId}"));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.PostAsync($"/api/v1/users/{o.Org.TechId}/deactivate", new { reason = "Left the company", rowVersion = (int)u["rowVersion"]! }));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(o.Org.Code, o.Org.TechEmail, fx.Password));

        var d = await Ok(await admin.GetAsync($"/api/v1/users/{o.Org.TechId}"));
        await R2.AssertStatusAsync((HttpStatusCode)422, await admin.PostAsync($"/api/v1/users/{o.Org.TechId}/reactivate", new { reason = "", rowVersion = (int)d["rowVersion"]! }));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.PostAsync($"/api/v1/users/{o.Org.TechId}/reactivate", new { reason = "Rehired", rowVersion = (int)d["rowVersion"]! }));
        var after = await Ok(await admin.GetAsync($"/api/v1/users/{o.Org.TechId}"));
        Assert.Equal("active", (string?)after["status"]);
        Assert.Equal(o.Org.TechId.ToString(), (string?)after["id"]);
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(o.Org.Code, o.Org.TechEmail, fx.Password));
        var audited = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'user.reactivated' AND entity_id = @u AND reason = 'Rehired'", ("u", o.Org.TechId)));
        Assert.Equal(1L, audited);
        // an active user cannot be reactivated
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/users/{o.Org.TechId}/reactivate", new { reason = "Again", rowVersion = (int)after["rowVersion"]! }));
    }

    [Fact] // PLT-16 AC6: effective access as of a date shows what the person held then (nothing before the assignment existed)
    public async Task PLT16_AC6_GivenAssignmentMadeToday_WhenAskingAsOfYesterdayAndToday_ThenOnlyTodayHasPermissions()
    {
        var o = await R2.OrgAsync(fx, "asof-access");
        var admin = await fx.AdminAsync(o);
        var today = DateOnly.Parse((string)(await Ok(await admin.GetAsync("/api/v1/audit/security")))["to"]!, System.Globalization.CultureInfo.InvariantCulture);
        var now = await Ok(await admin.GetAsync($"/api/v1/users/{o.Org.TechId}/effective-access?asOf={today:yyyy-MM-dd}"));
        Assert.Contains("assets.view", now["permissions"]!.AsArray().Select(p => (string?)p));
        var before = await Ok(await admin.GetAsync($"/api/v1/users/{o.Org.TechId}/effective-access?asOf={today.AddDays(-1):yyyy-MM-dd}"));
        Assert.Empty(before["permissions"]!.AsArray());
        // another organization's user is not found
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await admin.GetAsync($"/api/v1/users/{fx.Bravo.TechId}/effective-access"));
    }

    [Fact] // PLT-13 AC4: a lockout alerts the organization's administrators (and only them)
    public async Task PLT13_AC4_GivenRepeatedFailures_WhenAccountLocks_ThenAdministratorsAlerted()
    {
        var o = await R2.OrgAsync(fx, "lock-alert");
        await LockAsync(o.Org.Code, o.Org.TechEmail);
        var alerts = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = 'account_locked' AND n.recipient_user_id = ANY(@admins) AND n.subject_record_id = @tech
            """, ("admins", new[] { o.Org.AdminId, o.Admin2Id }), ("tech", o.Org.TechId)));
        Assert.Equal(2L, alerts);
        var techAlerts = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = 'account_locked' AND n.recipient_user_id = @tech
            """, ("tech", o.Org.TechId)));
        Assert.Equal(0L, techAlerts);
    }

    [Fact] // PLT-13 AC5: the last locked-out administrator is restored by break-glass on the server; the use is audited; non-admins are refused
    public async Task PLT13_AC5_GivenLockedAdministrator_WhenBreakGlassUnlock_ThenAccessRestoredAndAudited()
    {
        var o = await R2.OrgAsync(fx, "break-glass");
        await LockAsync(o.Org.Code, o.Org.AdminEmail);
        Assert.Equal((HttpStatusCode)423, await SignInStatusAsync(o.Org.Code, o.Org.AdminEmail, fx.Password));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            BreakGlass.RunAsync(fx.Services, ["break-glass-unlock", "--org", o.Org.Code, "--email", o.Org.TechEmail, "--reason", "Technician is not an administrator"]));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            BreakGlass.RunAsync(fx.Services, ["break-glass-unlock", "--org", o.Org.Code, "--email", o.Org.AdminEmail, "--reason", "short"]));
        await BreakGlass.RunAsync(fx.Services, ["break-glass-unlock", "--org", o.Org.Code, "--email", o.Org.AdminEmail, "--reason", "Sole administrator locked out; ticket IT-4411"]);

        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(o.Org.Code, o.Org.AdminEmail, fx.Password));
        var audited = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @u AND reason LIKE '%IT-4411%'", ("a", BreakGlass.Action), ("u", o.Org.AdminId)));
        Assert.Equal(1L, audited);
    }

    [Fact] // PLT-10 AC4: the reporting views are security_invoker: as A they return no B rows (control: the superuser sees B's row)
    public async Task PLT10_AC4_GivenReportingViews_WhenReadAsOrgA_ThenNoOrgBRows()
    {
        long bAsSuper;
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            bAsSuper = await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM reporting.v_audit_chain_health WHERE org_id = @b", ("b", fx.Bravo.OrgId));
        }

        Assert.True(bAsSuper > 0, "control: B has an audit chain head");
        foreach (var view in new[] { "reporting.v_audit_chain_health", "reporting.v_data_quality_open", "rules.v_purge_candidates" })
        {
            var bRows = await fx.AsAppAsync(fx.Alpha.OrgId, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM {view} WHERE org_id = @b", ("b", fx.Bravo.OrgId)));
            Assert.Equal(0L, bRows);
            var noContext = await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM {view}"));
            Assert.Equal(0L, noContext);
        }

        Assert.Equal(1L, await fx.AsAppAsync(fx.Alpha.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM reporting.v_audit_chain_health")));
    }
}
