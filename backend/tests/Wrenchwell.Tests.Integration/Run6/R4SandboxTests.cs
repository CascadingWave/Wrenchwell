using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R4Fix;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R4a, PLT-32 (sandbox organizations; r4_contract.md section 0 PLT-32, Addendum A8, digest R4.7): created by the operator only
/// (POST /operator/sandboxes, operator realm; a tenant administrator gets 401/403), platform.organization.org_kind production | sandbox
/// (default production, immutable), outbound email outbox rows of a sandbox are 'suppressed' and never handed to mail, a distinct key prefix
/// (wws_ per digest, wwt_ per entry: anything but wwk_) and a forged prefix kind is refused 401 key_kind_mismatch, exports carry the file-name
/// prefix SANDBOX- and the header X-Ww-Environment: sandbox (production carries neither), /auth/me reports the environment (banner), reset is
/// sandbox-only. R4Q6: behaviour tests use a seeded organization switched to sandbox by the superuser (setup only). R4Q9: a sandbox template is
/// created with templates' kind = "sandbox". Red until R4.
/// </summary>
public sealed class R4SandboxTests(TestDatabase fx)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (SeededOrg Org, ApiClient Admin)? _sandbox;
    private static (SeededOrg Org, ApiClient Admin)? _production;

    private async Task<(SeededOrg Org, ApiClient Admin)> SandboxAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_sandbox is { } s) return s;
            var made = await FreshOrgAsync(fx, "qa-sbx");
            await MarkSandboxAsync(fx, made.Org.OrgId);
            _sandbox = made;
            return made;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(SeededOrg Org, ApiClient Admin)> ProductionAsync()
    {
        await Gate.WaitAsync();
        try
        {
            return _production ??= await FreshOrgAsync(fx, "qa-prd");
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<Guid> SandboxTemplateAsync(OperatorSession op, string kind = "sandbox")
    {
        var res = await op.Client.PostAsync("/api/v1/operator/templates", new
        {
            name = $"QA {kind} template {Hex(6)}",
            kind,
            defaultConfig = """{"licensee_display_name": "QA Licensee", "diagnostics_opt_in": false}""",
            defaultPackSwitches = """{"core": "on"}""",
            defaultRoles = """["Administrator", "Technician"]""",
            firstAdminInvitation = """{"subject": "Welcome", "message": "Your sandbox is ready."}""",
        });
        return Inv.Id(await Ok2xxAsync(res, "create template"));
    }

    private static async Task<HttpResponseMessage> CreateSandboxAsync(ApiClient c, Guid template, string code) =>
        await Inv.OpPostAsync(c, Sandboxes, new Dictionary<string, object?>
        {
            ["name"] = "QA sandbox " + code, ["code"] = code, ["templateId"] = template, ["parentOrgId"] = null, ["defaultTimeZone"] = "America/Chicago",
            ["firstAdminEmail"] = $"admin@{code}.test",
        });

    [Fact] // PLT-32-AC1 / A8: the operator creates a sandbox (202 provisioning); the organization exists with org_kind sandbox; reporting.sandbox.created is audited in the new organization
    public async Task PLT32_AC1_GivenOperator_WhenCreatingSandbox_ThenOrgKindSandboxAndAudited()
    {
        var op = await fx.AdminAsync();
        var code = $"qa-sbx-{Guid.NewGuid().ToString("N")[..6]}";
        var created = await Ok2xxAsync(await CreateSandboxAsync(op.Client, await SandboxTemplateAsync(op), code), "create sandbox");
        var id = Inv.Id(created);
        Assert.Equal("sandbox", await SuperScalarAsync(fx, "SELECT org_kind FROM platform.organization WHERE id = @o", ("o", id)));
        if (FindType("SandboxSeedJob", "SandboxSeedJobs", "SandboxJobs") is not null) await RunJobAsync(fx, id, "SandboxSeedJob", "SandboxSeedJobs", "SandboxJobs");
        Assert.True(await fx.AuditCountAsync(id, SandboxCreated) >= 1, "reporting.sandbox.created audited in the sandbox");
    }

    [Fact] // PLT-32-AC2: a production template cannot make a sandbox (422 sandbox_template_invalid); nothing is created
    public async Task PLT32_AC2_GivenProductionTemplate_WhenCreatingSandbox_Then422()
    {
        var op = await fx.AdminAsync();
        var template = await Ops.TemplateAsync(op, "QA production template " + Hex(6));
        var code = $"qa-sbx-{Guid.NewGuid().ToString("N")[..6]}";
        await RefusedAnyAsync(await CreateSandboxAsync(op.Client, template, code), 422, "sandbox from a production template", "sandbox_template_invalid");
        Assert.Equal("0", await SuperScalarAsync(fx, "SELECT count(*)::text FROM platform.organization WHERE code = @c", ("c", code)));
    }

    [Fact] // PLT-32-AC3: a tenant administrator (every tenant permission) calling the operator sandbox endpoints is 401/403; nothing is created
    public async Task PLT32_AC3_GivenTenantAdministrator_WhenCallingSandboxEndpoints_ThenRefused()
    {
        var (org, admin) = await ProductionAsync();
        var code = $"qa-sbx-{Guid.NewGuid().ToString("N")[..6]}";
        var res = await CreateSandboxAsync(admin, Guid.CreateVersion7(), code);
        Assert.True(res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"tenant create: 401/403, got {(int)res.StatusCode}");
        var list = await admin.GetAsync(Sandboxes);
        Assert.True(list.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"tenant list: 401/403, got {(int)list.StatusCode}");
        Assert.Equal("0", await SuperScalarAsync(fx, "SELECT count(*)::text FROM platform.organization WHERE code = @c", ("c", code)));
        _ = org;
    }

    [Fact] // PLT-32-AC10: a production organization provisioned as before defaults to org_kind production; the operator reset of a production organization is 409 sandbox_only_operation
    public async Task PLT32_AC10_GivenProductionOrg_WhenRead_ThenProductionAndResetRefused()
    {
        var (org, _) = await ProductionAsync();
        Assert.Equal("production", await SuperScalarAsync(fx, "SELECT org_kind FROM platform.organization WHERE id = @o", ("o", org.OrgId)));
        var op = await fx.AdminAsync();
        var res = await Inv.OpPostAsync(op.Client, $"{Sandboxes}/{org.OrgId}/reset", new Dictionary<string, object?> { ["reason"] = "QA reset probe", ["confirmCode"] = org.Code });
        await RefusedAnyAsync(res, 409, "reset of a production organization", "sandbox_only_operation");
    }

    [Fact] // BR-49: org_kind is set once: a later UPDATE (even as the superuser with triggers on) is refused by the database
    public async Task PLT32_BR49_GivenOrganization_WhenOrgKindUpdated_ThenRefused()
    {
        var (org, _) = await ProductionAsync();
        await using var su = await fx.OpenAsync(DbRole.Super);
        var ex = await Sql.RaisesAsync(su, "UPDATE platform.organization SET org_kind = 'sandbox', row_version = row_version + 1 WHERE id = @o", ("o", org.OrgId));
        Assert.StartsWith("WW", ex.SqlState, StringComparison.Ordinal);
    }

    private async Task<Guid> NotifyAsync(Guid org, Guid user)
    {
        var result = await fx.RunAsync(org, sp => sp.GetRequiredService<INotifier>().NotifyAsync(new NotifyRequest(NotificationTypes.WarrantyExpiring, [user],
            new Dictionary<string, string> { ["asset"] = "Pump 7 (QA)", ["date"] = "2027-01-31" })));
        return result.Recipients.Single().NotificationId;
    }

    [Fact] // PLT-32-AC5 / A8: a sandbox's email outbox rows are written 'suppressed' and the notification job hands nothing to mail; the in-app notice is visible; a production organization's row is pending as before
    public async Task PLT32_AC5_GivenSandbox_WhenEmailNotified_ThenOutboxSuppressedNothingSent()
    {
        var (sbx, sbxAdmin) = await SandboxAsync();
        var (prd, prdAdmin) = await ProductionAsync();
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(sbxAdmin, sink);
        await R3.UseSinkAsync(prdAdmin, sink);

        var n = await NotifyAsync(sbx.OrgId, sbx.AdminId);
        var p = await NotifyAsync(prd.OrgId, prd.AdminId);
        var sbxStatus = await fx.AsAppAsync(sbx.OrgId, c => Sql.RowsAsync(c, "SELECT status FROM app.outbox_message WHERE notification_id = @n AND channel = 'email'", ("n", n)));
        Assert.NotEmpty(sbxStatus);
        Assert.All(sbxStatus, s => Assert.Equal("suppressed", s));
        Assert.Equal(1L, await fx.CountAsync(sbx.OrgId, "SELECT count(*) FROM app.notification WHERE id = @n", ("n", n)));

        await Wrenchwell.Hosting.NotificationJobs.RunInScopeAsync(fx.Services.GetRequiredService<IServiceScopeFactory>(), sbx.OrgId, CancellationToken.None);
        Assert.All(await fx.AsAppAsync(sbx.OrgId, c => Sql.RowsAsync(c, "SELECT status FROM app.outbox_message WHERE notification_id = @n AND channel = 'email'", ("n", n))),
            s => Assert.Equal("suppressed", s));
        Assert.DoesNotContain(sink.Messages, m => m.To.Any(t => t.Contains(sbx.Code, StringComparison.OrdinalIgnoreCase)));

        var prdStatus = await fx.AsAppAsync(prd.OrgId, c => Sql.RowsAsync(c, "SELECT status FROM app.outbox_message WHERE notification_id = @n AND channel = 'email'", ("n", p)));
        Assert.NotEmpty(prdStatus);
        Assert.DoesNotContain("suppressed", prdStatus);
    }

    [Fact] // PLT-32-AC6 / A8: a sandbox CSV export is named SANDBOX-... and answers X-Ww-Environment: sandbox; a production export has neither
    public async Task PLT32_AC6_GivenSandbox_WhenExporting_ThenPrefixAndHeader()
    {
        var (_, sbxAdmin) = await SandboxAsync();
        var (_, prdAdmin) = await ProductionAsync();

        var s = await sbxAdmin.GetAsync(R3Fix.ExportPath("RW-WO-01"));
        Assert.Equal(HttpStatusCode.OK, s.StatusCode);
        var name = s.Content.Headers.ContentDisposition?.FileNameStar ?? s.Content.Headers.ContentDisposition?.FileName ?? string.Empty;
        Assert.StartsWith("SANDBOX-", name.Trim('"'), StringComparison.Ordinal);
        Assert.True(s.Headers.TryGetValues("X-Ww-Environment", out var env) && env.Single() == "sandbox", "X-Ww-Environment: sandbox");

        var p = await prdAdmin.GetAsync(R3Fix.ExportPath("RW-WO-01"));
        Assert.Equal(HttpStatusCode.OK, p.StatusCode);
        var pName = p.Content.Headers.ContentDisposition?.FileNameStar ?? p.Content.Headers.ContentDisposition?.FileName ?? string.Empty;
        Assert.DoesNotContain("SANDBOX", pName, StringComparison.OrdinalIgnoreCase);
        Assert.False(p.Headers.TryGetValues("X-Ww-Environment", out var pe) && pe.Single() == "sandbox");
    }

    [Fact] // PLT-32-AC4 / P 14 row 31: the banner is fed by the environment on the signed-in identity: sandbox for a sandbox user, production otherwise
    public async Task PLT32_AC4_GivenSandboxUser_WhenReadingMe_ThenEnvironmentSandbox()
    {
        var (_, sbxAdmin) = await SandboxAsync();
        var (_, prdAdmin) = await ProductionAsync();
        Assert.Equal("sandbox", Rpt.S(await Inv.StatusAsync(await sbxAdmin.GetAsync("/api/v1/auth/me"), HttpStatusCode.OK, "me (sandbox)"), "environment"));
        Assert.Equal("production", Rpt.S(await Inv.StatusAsync(await prdAdmin.GetAsync("/api/v1/auth/me"), HttpStatusCode.OK, "me (production)"), "environment"));
    }

    [Fact] // PLT-32-AC7: a sandbox key has its own prefix (not wwk_) and works inside the sandbox; a production key presented with the sandbox prefix kind is 401 and audited security.api_key_refused reason key_kind_mismatch
    public async Task PLT32_AC7_GivenKeysOfBothKinds_WhenPresented_ThenPrefixKindEnforced()
    {
        var (sbx, sbxAdmin) = await SandboxAsync();
        var (prd, prdAdmin) = await ProductionAsync();
        var (_, sKey, _) = await KeyAsync(sbxAdmin, sbx.AdminId, "QA sandbox key", "assets.view");
        Assert.False(sKey.StartsWith("wwk_", StringComparison.Ordinal), "a sandbox key has a distinct prefix: " + sKey[..Math.Min(8, sKey.Length)]);
        Assert.StartsWith("ww", sKey, StringComparison.Ordinal);
        using (var http = R6.Machine(fx, sKey)) Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/v1/assets")).StatusCode);

        var (_, pKey, pKeyId) = await KeyAsync(prdAdmin, prd.AdminId, "QA production key", "assets.view");
        Assert.StartsWith("wwk_", pKey, StringComparison.Ordinal);
        var forged = sKey[..4] + pKey[4..];
        var before = await fx.CountAsync(prd.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.api_key_refused' AND new_value->>'reason' = 'key_kind_mismatch'");
        using (var http = R6.Machine(fx, forged)) Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/v1/assets")).StatusCode);
        Assert.Equal(before + 1, await fx.CountAsync(prd.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.api_key_refused' AND new_value->>'reason' = 'key_kind_mismatch'"));
        using (var http = R6.Machine(fx, pKey)) Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/v1/assets")).StatusCode); // control
        _ = pKeyId;
    }

    [Fact] // PLT-32-AC10: a production user and a sandbox user each get 404 for the other's records (tenant isolation holds across kinds)
    public async Task PLT32_AC10_GivenBothKinds_WhenReadingTheOthersRecords_Then404()
    {
        var (sbx, sbxAdmin) = await SandboxAsync();
        var (prd, prdAdmin) = await ProductionAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await sbxAdmin.GetAsync($"/api/v1/users/{prd.AdminId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await prdAdmin.GetAsync($"/api/v1/users/{sbx.AdminId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await sbxAdmin.GetAsync($"/api/v1/users/{sbx.AdminId}")).StatusCode); // control
    }
}
