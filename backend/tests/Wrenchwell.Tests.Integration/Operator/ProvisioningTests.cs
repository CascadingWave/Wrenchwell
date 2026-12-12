using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Operator;

/// <summary>
/// PLT-44 provisioning from a versioned template through the operator console API. The platform row is written as
/// ww_operator; the tenant baseline, template configuration, pack switches and the first administrator invitation are
/// written by the application role under the new organization's context (checked here as ww_app and as the superuser).
/// </summary>
public sealed class ProvisioningTests(TestDatabase fx)
{
    private static Task<JsonObject> Ok(HttpResponseMessage res) => R2.OkJsonAsync(res);

    [Fact] // PLT-44 AC1: active with the template's defaults and pack switches, a first-administrator invitation (accept link shown once) and a lifecycle event
    public async Task PLT44_AC1_GivenTemplateAndFirstAdmin_WhenProvisioned_ThenActiveWithBaselineAndInvitation()
    {
        var op = await fx.AdminAsync();
        var templateId = await Ops.TemplateAsync(op, "QA standard");
        var result = await Ops.ProvisionAsync(op, templateId, "qa-maple", "Maple Plastics QA", "first.admin@maple.test");
        var org = Guid.Parse((string)result["organizationId"]!);
        Assert.Equal("active", (string?)result["status"]);
        var accept = (string)result["firstAdminAcceptPath"]!;
        Assert.True(accept.StartsWith("/invitation/", StringComparison.Ordinal) || accept.StartsWith("/invitation#", StringComparison.Ordinal), accept);

        var detail = await Ok(await op.Client.GetAsync($"/api/v1/operator/tenants/{org}"));
        Assert.Equal("QA standard", (string?)detail["templateName"]);
        Assert.Equal(1, (int)detail["templateVersion"]!);
        // the accept link is never shown again
        Assert.DoesNotContain("invitation", detail.ToJsonString(), StringComparison.OrdinalIgnoreCase);

        Assert.Equal(8L, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.role WHERE baseline")));
        Assert.Equal("QA Licensee|False", (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT licensee_display_name, diagnostics_opt_in FROM app.tenant_configuration")))[0]);
        Assert.Equal(1L, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_chain_head")));
        Assert.Equal(["core|on"], await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT p.code, s.state FROM app.pack_switch s JOIN platform.pack p ON p.id = s.pack_id")));
        Assert.Equal(["first.admin@maple.test|pending"], await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT email, status FROM app.invitation")));
        Assert.Contains(await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT action, actor_kind FROM audit.audit_event")), r => r == "organization.provisioned|operator");
        Assert.Equal(["created|Provisioned from QA standard v1||"], await fx.LifecycleAsync(org));
        Assert.Single(await fx.ActionLogAsync("tenant.provisioned", org));

        // the one-time link works: the first administrator sets a password and signs in with MFA enrolment
        var token = LinkTokens.Of(accept);
        await R2.AssertStatusAsync(HttpStatusCode.OK, await new ApiClient(fx.Api).PostAsync($"/api/v1/auth/invitations/{token}", new { password = fx.Password }));
        var first = await ApiClient.SignInWithEnrolmentAsync(fx.Api, "qa-maple", "first.admin@maple.test", fx.Password);
        var me = await Ok(await first.GetAsync("/api/v1/auth/me"));
        Assert.Contains("users.administer", me["permissions"]!.AsArray().Select(p => (string?)p));
    }

    [Fact] // PLT-44 AC2 negative: no record of another organization exists in the new one
    public async Task PLT44_AC2_GivenExistingTenantsWithData_WhenProvisioned_ThenNothingCopied()
    {
        var op = await fx.AdminAsync();
        var templateId = await Ops.TemplateAsync(op, "QA copy check");
        var org = Guid.Parse((string)(await Ops.ProvisionAsync(op, templateId, "qa-fresh", "Fresh Start QA", "admin@fresh.test"))["organizationId"]!);
        await using var conn = await fx.OpenAsync(DbRole.Super);
        long Count(string table) => Sql.ScalarAsync<long>(conn, $"SELECT count(*) FROM {table} WHERE org_id = @o", ("o", org)).GetAwaiter().GetResult();
        Assert.Equal(0L, Count("app.site"));
        Assert.Equal(0L, Count("app.asset"));
        Assert.Equal(0L, Count("app.location_node"));
        Assert.Equal(0L, Count("app.file_object"));
        Assert.Equal(0L, Count("audit.export_manifest"));
        Assert.Equal(2L, Count("app.app_user")); // the reserved system actor and the invited first administrator
        var emails = await Sql.RowsAsync(conn, "SELECT email FROM app.app_user WHERE org_id = @o ORDER BY email", ("o", org));
        Assert.Equal(["admin@fresh.test", "system@wrenchwell.invalid"], emails);
        // control: the existing organizations still hold their own data
        Assert.True(await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM app.site WHERE org_id = @o", ("o", fx.Alpha.OrgId)) >= 1);
        // no row of any other organization changed org_id into the new one
        Assert.Equal(0L, await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM app.app_user WHERE org_id = @o AND email LIKE '%qa-alpha%'", ("o", org)));
    }

    [Theory] // PLT-44 AC3: a name or short code used anywhere in the installation is refused
    [InlineData("qa-alpha", "Brand New Name")]
    [InlineData("qa-brandnew", "Alpha Test Facilities")]
    [InlineData("qa-brandnew2", "  alpha test facilities ")]
    public async Task PLT44_AC3_GivenUsedNameOrCode_WhenProvisioning_ThenRefused(string code, string name)
    {
        var op = await fx.AdminAsync();
        var templateId = await Ops.TemplateAsync(op, $"QA dup {code}");
        var res = await op.Client.PostAsync("/api/v1/operator/tenants", new { templateId, name, code, defaultTimeZone = "America/Chicago", firstAdminEmail = "a@dup.test" });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        await using var conn = await fx.OpenAsync(DbRole.Operator);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM platform.organization WHERE code LIKE 'qa-brandnew%'"));
    }

    [Fact] // PLT-44 negative: missing and malformed fields are refused by field; nothing is created
    public async Task PLT44_GivenInvalidProvisionRequest_WhenSubmitted_ThenRefusedByField()
    {
        var op = await fx.AdminAsync();
        var res = await op.Client.PostAsync("/api/v1/operator/tenants", new { templateId = (Guid?)null, name = " ", code = "X", defaultTimeZone = "Mars/Base", firstAdminEmail = "not-an-email" });
        Assert.Equal((HttpStatusCode)422, res.StatusCode);
        var errors = (await ApiClient.JsonAsync(res))["errors"]!.AsObject();
        foreach (var f in new[] { "templateId", "name", "code", "defaultTimeZone", "firstAdminEmail" }) Assert.True(errors.ContainsKey(f), f);
        var tooLong = await op.Client.PostAsync("/api/v1/operator/tenants", new { templateId = Guid.NewGuid(), name = new string('n', 201), code = "qa-long", defaultTimeZone = "America/Chicago", firstAdminEmail = "a@b.test" });
        Assert.Equal((HttpStatusCode)422, tooLong.StatusCode);
    }

    [Fact] // PLT-44 AC4: a template edited after use records a new version; the organization keeps the version it came from
    public async Task PLT44_AC4_GivenTemplateEditedAfterUse_WhenTenantViewed_ThenKeepsItsVersion()
    {
        var op = await fx.AdminAsync();
        var v1 = await Ops.TemplateAsync(op, "QA versioned");
        var org = Guid.Parse((string)(await Ops.ProvisionAsync(op, v1, "qa-versioned", "Versioned QA", "admin@versioned.test"))["organizationId"]!);
        var current = await Ok(await op.Client.GetAsync($"/api/v1/operator/templates/{v1}"));
        // stale row version: refused
        await R2.AssertStatusAsync((HttpStatusCode)412, await op.Client.PutAsync($"/api/v1/operator/templates/{v1}", new { name = "QA versioned", defaultConfig = "{}", defaultRoles = """["Administrator"]""", rowVersion = 99 }));
        var v2 = await Ok(await op.Client.PutAsync($"/api/v1/operator/templates/{v1}", new
        {
            name = "QA versioned", defaultConfig = """{"diagnostics_opt_in": true}""", defaultPackSwitches = """{"core": "off"}""", defaultRoles = """["Administrator"]""",
            rowVersion = (int)current["rowVersion"]!,
        }));
        Assert.Equal(2, (int)v2["version"]!);
        Assert.NotEqual(v1.ToString(), (string?)v2["id"]);
        var old = await Ok(await op.Client.GetAsync($"/api/v1/operator/templates/{v1}"));
        Assert.False((bool)old["active"]!);
        Assert.False((bool)old["isLatest"]!);
        var list = await R2.OkArrayAsync(await op.Client.GetAsync("/api/v1/operator/templates?search=QA versioned"));
        Assert.Equal(2, (int)list.Single()!["version"]!);

        var detail = await Ok(await op.Client.GetAsync($"/api/v1/operator/tenants/{org}"));
        Assert.Equal(1, (int)detail["templateVersion"]!);
        // provisioning from the superseded version is refused
        var res = await op.Client.PostAsync("/api/v1/operator/tenants", new { templateId = v1, name = "From Old", code = "qa-fromold", defaultTimeZone = "America/Chicago", firstAdminEmail = "a@old.test" });
        Assert.Equal((HttpStatusCode)422, res.StatusCode);
    }

    [Fact] // PLT-44 AC5: the same provisioning run twice is refused the second time; no duplicate organization
    public async Task PLT44_AC5_GivenSameInputsTwice_WhenProvisioned_ThenSecondRefusedNoDuplicate()
    {
        var op = await fx.AdminAsync();
        var templateId = await Ops.TemplateAsync(op, "QA repeat");
        await Ops.ProvisionAsync(op, templateId, "qa-repeat", "Repeat QA", "admin@repeat.test");
        var again = await op.Client.PostAsync("/api/v1/operator/tenants", new { templateId, name = "Repeat QA", code = "qa-repeat", defaultTimeZone = "America/Chicago", firstAdminEmail = "admin@repeat.test" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        await using var conn = await fx.OpenAsync(DbRole.Operator);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM platform.organization WHERE code = 'qa-repeat'"));
    }

    [Theory] // PLT-44 (template JSON validated against known keys): unknown keys, unknown packs, unknown roles and bad JSON are refused by field
    [InlineData("""{"password_min_length": 4}""", null, null, null, "defaultConfig")]
    [InlineData("""{"licensee_display_name": 5}""", null, null, null, "defaultConfig")]
    [InlineData("not json", null, null, null, "defaultConfig")]
    [InlineData(null, """{"no_such_pack": "on"}""", null, null, "defaultPackSwitches")]
    [InlineData(null, """{"core": "maybe"}""", null, null, "defaultPackSwitches")]
    [InlineData(null, null, """["Administrator", "Wizard"]""", null, "defaultRoles")]
    [InlineData(null, null, """["Technician"]""", null, "defaultRoles")]
    [InlineData(null, null, null, """{"cc": "everyone@x.test"}""", "firstAdminInvitation")]
    public async Task PLT44_GivenTemplateWithUnknownKey_WhenSaved_ThenRefused(string? config, string? packs, string? roles, string? invitation, string field)
    {
        var op = await fx.AdminAsync();
        var name = "QA bad " + Guid.NewGuid().ToString("N")[..8];
        var res = await op.Client.PostAsync("/api/v1/operator/templates", new { name, defaultConfig = config, defaultPackSwitches = packs, defaultRoles = roles, firstAdminInvitation = invitation });
        Assert.Equal((HttpStatusCode)422, res.StatusCode);
        Assert.True((await ApiClient.JsonAsync(res))["errors"]!.AsObject().ContainsKey(field));
        var list = await R2.OkArrayAsync(await op.Client.GetAsync($"/api/v1/operator/templates?search={name}"));
        Assert.Empty(list);
    }

    [Fact] // PLT-44 template list: name, version and active state; deactivate and reactivate; empty name refused
    public async Task PLT44_GivenTemplates_WhenListedAndDeactivated_ThenNameVersionActiveShown()
    {
        var op = await fx.AdminAsync();
        await R2.AssertStatusAsync((HttpStatusCode)422, await op.Client.PostAsync("/api/v1/operator/templates", new { name = "" }));
        var id = await Ops.TemplateAsync(op, "QA toggle");
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await op.Client.PostAsync("/api/v1/operator/templates", new { name = "QA toggle" }));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await op.Client.PostAsync($"/api/v1/operator/templates/{id}/deactivate", null));
        var inactive = await R2.OkArrayAsync(await op.Client.GetAsync("/api/v1/operator/templates?search=QA toggle&active=false"));
        Assert.Equal("QA toggle|1|false", $"{inactive.Single()!["name"]}|{inactive.Single()!["version"]}|{inactive.Single()!["active"]}");
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await op.Client.PostAsync($"/api/v1/operator/templates/{id}/reactivate", null));
        var active = await R2.OkArrayAsync(await op.Client.GetAsync("/api/v1/operator/templates?search=QA toggle&active=true"));
        Assert.Single(active);
    }
}
