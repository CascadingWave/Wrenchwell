using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Config;

/// <summary>Organization settings (PLT-45), branding (PLT-38) and creator-cannot-approve as a setting (D33/D34), round R3.</summary>
public sealed class SettingsTests(TestDatabase fx)
{
    private static Task<JsonObject> Ok(HttpResponseMessage res) => R2.OkJsonAsync(res);

    private static object Policy(JsonObject s, int? idle = null, int? absolute = null, int? minLength = null, string? note = null)
    {
        var p = s["policy"]!;
        return new
        {
            passwordMinLength = minLength ?? (int)p["passwordMinLength"]!, passwordHistoryDepth = (int)p["passwordHistoryDepth"]!, passwordAgingDays = (int?)p["passwordAgingDays"],
            lockoutThreshold = (int)p["lockoutThreshold"]!, lockoutMinutes = (int)p["lockoutMinutes"]!, sessionIdleMinutes = idle ?? (int)p["sessionIdleMinutes"]!,
            sessionAbsoluteMinutes = absolute ?? (int)p["sessionAbsoluteMinutes"]!, rowVersion = (int)s["rowVersion"]!, note,
        };
    }

    [Fact] // PLT-45 AC1 + AC4: each organization reads its own settings; a change in A never alters B; B's row is invisible in A's scope
    public async Task PLT45_AC1_AC4_GivenTwoOrganizations_WhenOneChanges_ThenTheOtherIsUnchanged()
    {
        var a = await R2.OrgAsync(fx, "set-a");
        var b = await R2.OrgAsync(fx, "set-b");
        var adminA = await fx.AdminAsync(a);
        var adminB = await fx.AdminAsync(b);
        var sa = await Ok(await adminA.GetAsync("/api/v1/settings"));
        var sb = await Ok(await adminB.GetAsync("/api/v1/settings"));
        Assert.NotEqual((string)sa["id"]!, (string)sb["id"]!);

        var changed = await Ok(await adminA.PutAsync("/api/v1/settings/organization", new { licenseeDisplayName = "Alpha Licensee Inc.", rowVersion = (int)sa["rowVersion"]!, note = "QA rename" }));
        Assert.Equal("Alpha Licensee Inc.", (string)changed["licenseeDisplayName"]!);
        await R2.OkJsonAsync(await adminA.PutAsync("/api/v1/settings/branding", new { topBar = "info", rowVersion = (int)changed["rowVersion"]!, note = (string?)null }));

        var sbAfter = await Ok(await adminB.GetAsync("/api/v1/settings"));
        Assert.Equal((string)sb["licenseeDisplayName"]!, (string)sbAfter["licenseeDisplayName"]!);
        Assert.Equal((int)sb["rowVersion"]!, (int)sbAfter["rowVersion"]!);
        Assert.Null((string?)sbAfter["branding"]!["topBar"]);
        Assert.Equal("info", (string?)(await Ok(await adminA.GetAsync("/api/v1/branding")))["topBar"]);

        // AC4 at the database: B's settings row id is not visible in A's scope (negative control: visible in B's)
        var bId = Guid.Parse((string)sb["id"]!);
        Assert.Equal(0L, await fx.AsAppAsync(a.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.tenant_configuration WHERE id = @id", ("id", bId))));
        Assert.Equal(1L, await fx.AsAppAsync(b.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.tenant_configuration WHERE id = @id", ("id", bId))));
        // A's write cannot reach B's row
        Assert.Equal(0, await fx.AsAppAsync(a.Org.OrgId, c => Sql.ExecAsync(c, "UPDATE app.tenant_configuration SET licensee_display_name = 'hijack', row_version = row_version + 1 WHERE id = @id", ("id", bId))));
    }

    [Fact] // PLT-45 AC2 + PLT-36 AC1 (setting): a changed idle timeout writes a change-log entry with the note, linked to the audit event with old and new values
    public async Task PLT45_AC2_GivenIdleTimeoutChange_WhenSaved_ThenChangeLogEntryAndAuditEvent()
    {
        var o = await R2.OrgAsync(fx, "set-log");
        var admin = await fx.AdminAsync(o);
        var s = await Ok(await admin.GetAsync("/api/v1/settings"));
        var oldIdle = (int)s["policy"]!["sessionIdleMinutes"]!;
        var saved = await Ok(await admin.PutAsync("/api/v1/settings/policy", Policy(s, idle: oldIdle - 5, note: "Security review")));
        Assert.Equal(oldIdle - 5, (int)saved["policy"]!["sessionIdleMinutes"]!);

        var log = await Ok(await admin.GetAsync("/api/v1/config-changes?itemType=setting"));
        var entry = log["items"]!.AsArray().First(e => ((string)e!["summary"]!).Contains("idle timeout", StringComparison.Ordinal))!;
        Assert.Equal("Security review", (string?)entry["note"]);
        Assert.Equal("Ada Admin", (string?)entry["byName"]);
        var ev = await Ok(await admin.GetAsync($"/api/v1/audit/events/{(string)entry["auditEventId"]!}"));
        Assert.Equal("configuration.updated", (string?)ev["action"]);
        Assert.Contains(oldIdle.ToString(System.Globalization.CultureInfo.InvariantCulture), (string?)ev["oldValue"], StringComparison.Ordinal);
        Assert.Contains((oldIdle - 5).ToString(System.Globalization.CultureInfo.InvariantCulture), (string?)ev["newValue"], StringComparison.Ordinal);

        // stale row version refused (concurrency), nothing changed
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, await admin.PutAsync("/api/v1/settings/policy", Policy(s, idle: 7)));
    }

    [Fact] // PLT-45 AC3: a non-administrator gets 403; an auditor reads but cannot change; unauthenticated is 401
    public async Task PLT45_AC3_GivenNonAdministrator_WhenCallingSettings_Then403()
    {
        var o = await R2.OrgAsync(fx, "set-perm");
        var tech = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.GetAsync("/api/v1/settings"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PutAsync("/api/v1/settings/organization", new { licenseeDisplayName = "x", rowVersion = 1 }));
        var auditorEmail = "auditor@qa-set-perm.test";
        await fx.CreateUserAsync(o.Org.OrgId, "Avery Auditor", auditorEmail, BaselineRoles.Auditor);
        var auditor = await fx.SessionAsync(o.Org.Code, auditorEmail);
        var s = await Ok(await auditor.GetAsync("/api/v1/settings"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await auditor.PutAsync("/api/v1/settings/policy", Policy(s, idle: 10)));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await new ApiClient(fx.Api).GetAsync("/api/v1/settings"));
    }

    [Fact] // PLT-45 AC5 + validation: no custom domain field; idle blank/zero, absolute below idle, and min length below the platform floor are refused
    public async Task PLT45_AC5_GivenSettings_WhenInspectedAndInvalidPolicy_ThenNoDomainAndRefused()
    {
        var o = await R2.OrgAsync(fx, "set-val");
        var admin = await fx.AdminAsync(o);
        var res = await admin.GetAsync("/api/v1/settings");
        var text = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("domain", text, StringComparison.OrdinalIgnoreCase);
        var s = (JsonNode.Parse(text) as JsonObject)!;
        Assert.False((bool)s["diagnosticsOptIn"]!); // off by default
        Assert.Contains(s["platformDefaults"]!.AsArray(), d => (string?)d!["key"] == "session.idle_minutes" && d["citation"] is not null);

        var r1 = await admin.PutAsync("/api/v1/settings/policy", Policy(s, idle: 0));
        await R2.AssertStatusAsync((HttpStatusCode)422, r1);
        Assert.NotNull((await ApiClient.JsonAsync(r1))["errors"]!["sessionIdleMinutes"]);
        var r2 = await admin.PutAsync("/api/v1/settings/policy", Policy(s, idle: 60, absolute: 30));
        Assert.NotNull((await ApiClient.JsonAsync(r2))["errors"]!["sessionAbsoluteMinutes"]);
        var floor = (int)(decimal)s["platformDefaults"]!.AsArray().First(d => (string?)d!["key"] == "password.min_length")!["number"]!;
        var r3 = await admin.PutAsync("/api/v1/settings/policy", Policy(s, minLength: floor - 1));
        Assert.NotNull((await ApiClient.JsonAsync(r3))["errors"]!["passwordMinLength"]);
        var unchanged = await Ok(await admin.GetAsync("/api/v1/settings"));
        Assert.Equal((int)s["rowVersion"]!, (int)unchanged["rowVersion"]!);
    }

    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0];

    [Fact] // PLT-38 AC1/AC2/AC3/AC4: logo upload rules, printed header with and without logo, B never reaches A's logo
    public async Task PLT38_GivenLogoUploads_WhenRenderingAndValidating_ThenAllowListSizeFallbackAndIsolation()
    {
        var a = await R2.OrgAsync(fx, "brand-a");
        var b = await R2.OrgAsync(fx, "brand-b");
        var adminA = await fx.AdminAsync(a);
        var adminB = await fx.AdminAsync(b);

        // AC2: no logo -> the name alone, no error
        var header = await Ok(await adminA.GetAsync("/api/v1/branding/print-header"));
        Assert.False(string.IsNullOrEmpty((string?)header["licenseeDisplayName"]));
        Assert.Null((string?)header["logoBase64"]);
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await adminA.GetAsync("/api/v1/branding/logo"));

        var s = await Ok(await adminA.GetAsync("/api/v1/settings"));
        var rv = (int)s["rowVersion"]!;
        // AC3: not an image type, a mislabelled file, an SVG with script, and a file over the size limit are refused
        foreach (var (name, type, data) in new[]
                 {
                     ("logo.txt", "text/plain", "hello"u8.ToArray()),
                     ("logo.png", "image/png", "not really a png"u8.ToArray()),
                     ("logo.svg", "image/svg+xml", "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8.ToArray()),
                     ("big.png", "image/png", Png.Concat(new byte[600 * 1024]).ToArray()),
                 })
        {
            var r = await adminA.PostAsync("/api/v1/settings/branding/logo", new { fileName = name, contentType = type, dataBase64 = Convert.ToBase64String(data), rowVersion = rv });
            await R2.AssertStatusAsync((HttpStatusCode)422, r);
            Assert.NotNull((await ApiClient.JsonAsync(r))["errors"]!["logo"]);
        }

        // AC1: a valid PNG is stored; the printed header shows the name and the logo
        var saved = await Ok(await adminA.PostAsync("/api/v1/settings/branding/logo", new { fileName = "acme.png", contentType = "image/png", dataBase64 = Convert.ToBase64String(Png), rowVersion = rv, note = "New logo" }));
        Assert.True((bool)saved["branding"]!["hasLogo"]!);
        header = await Ok(await adminA.GetAsync("/api/v1/branding/print-header"));
        Assert.Equal(Convert.ToBase64String(Png), (string?)header["logoBase64"]);
        var logo = await adminA.GetAsync("/api/v1/branding/logo");
        await R2.AssertStatusAsync(HttpStatusCode.OK, logo);
        Assert.Equal("image/png", logo.Content.Headers.ContentType?.MediaType);
        Assert.Contains("sandbox", logo.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);

        // AC4: B's branding never shows A's logo; A's stored file is not visible in B's scope
        Assert.False((bool)(await Ok(await adminB.GetAsync("/api/v1/branding")))["hasLogo"]!);
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await adminB.GetAsync("/api/v1/branding/logo"));
        Assert.Null((string?)(await Ok(await adminB.GetAsync("/api/v1/branding/print-header")))["logoBase64"]);
        var fileId = await fx.AsAppAsync(a.Org.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT logo_file_id FROM app.tenant_configuration"));
        Assert.Equal(0L, await fx.AsAppAsync(b.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.file_object WHERE id = @id", ("id", fileId))));
    }

    [Fact] // D33/D34 as an organization setting: default On; Off needs a note and is logged; only administrators change it. Since R6f (D84, observation 7) rule-set approval is two-person whatever the setting says
    public async Task D34_GivenCreatorCannotApproveSetting_WhenOnAndOff_ThenOwnRuleApprovalRefusedEitherWay()
    {
        var o = await R2.OrgAsync(fx, "approvals");
        var admin = await fx.AdminAsync(o);
        var today = await fx.TodayAsync(o.Org.OrgId);
        object Draft(string citation) => new
        {
            name = "assets.warranty_defaults", effectiveFrom = today, sourceCitation = citation,
            values = new[] { new { key = "warranty.default_alert_lead_days", number = 45m, unit = "days" } },
        };

        var s = await Ok(await admin.GetAsync("/api/v1/settings"));
        Assert.True((bool)s["creatorCannotApprove"]!); // default On from rule data
        var d1 = (string)(await Ok(await admin.PostAsync("/api/v1/rules/drafts", Draft("QA own approval 1"))))["id"]!;
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.PostAsync($"/api/v1/rules/versions/{d1}/approve", null));

        // turning it Off needs a note
        await R2.AssertStatusAsync((HttpStatusCode)422, await admin.PutAsync("/api/v1/settings/approvals", new { creatorCannotApprove = false, note = (string?)null }));
        var off = await Ok(await admin.PutAsync("/api/v1/settings/approvals", new { creatorCannotApprove = false, note = "Single-administrator site" }));
        Assert.False((bool)off["creatorCannotApprove"]!);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.PostAsync($"/api/v1/rules/versions/{d1}/approve", null)); // fixed separation (R6f)
        var log = await Ok(await admin.GetAsync("/api/v1/config-changes?search=creator"));
        Assert.Contains(log["items"]!.AsArray(), e => (string?)e!["note"] == "Single-administrator site");

        // back On: refused again
        await Ok(await admin.PutAsync("/api/v1/settings/approvals", new { creatorCannotApprove = true, note = "Policy restored" }));
        var d2 = (string)(await Ok(await admin.PostAsync("/api/v1/rules/drafts", Draft("QA own approval 2"))))["id"]!;
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.PostAsync($"/api/v1/rules/versions/{d2}/approve", null));
        // only an organization administrator (administer) may change it: a technician cannot
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await (await fx.TechAsync(o)).PutAsync("/api/v1/settings/approvals", new { creatorCannotApprove = false, note = "x" }));
    }
}
