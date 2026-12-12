using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Rec;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1c, SAF-24 permissions: the new verbs, role templates instantiated per person and site, and the template restriction (S22, S31;
/// forks F506, F537, F575), red first. F537 (Orchestrator-accepted) annotates SAF-24 AC3: NO baseline role, the Administrator and the Auditor
/// included, holds pack_records.approve, permits.administer, permits.templates or retention.acknowledge_floor, before or after the baseline
/// upgrades; a person gets them only through a role template instance (or a custom role an administrator builds). The templates are the
/// shipped ones (safety_coordinator, authorized_employee); the restricted record types are the fixture pair &lt;pack&gt;_restricted
/// (authorized_employee) and &lt;pack&gt;_coordinated (safety_coordinator). Contract: R12RecordSupport.cs E6. Dates: 2027-03-15 (the entry's
/// instantiation reason).
/// </summary>
public sealed class R1RoleTemplateTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Mar15 = Utc(2027, 3, 15, 15);

    private static readonly (string Area, string Action)[] NewVerbs = [("pack_records", "approve"), ("permits", "administer"), ("permits", "templates"), ("retention", "acknowledge_floor")];

    // ============================================================================ AC3 verbs (F537)

    [Fact] // SAF-24-AC3 / S22 / S31 / F506: the platform catalog holds the four permissions as sensitive; GET /permissions lists them; a custom role can be granted them (NC: they exist)
    public async Task SAF24_AC3_GivenCatalog_WhenRead_ThenFourSensitivePermissions()
    {
        var x = await R12Pack.OrgAsync(fx, "rt-cat", Mar15);
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            foreach (var (area, action) in NewVerbs)
                Assert.True(await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM platform.permission WHERE area = @a AND action = @v AND sensitive", ("a", area), ("v", action)) == 1,
                    $"platform.permission {area}.{action} exists and is sensitive");
        }

        var catalog = await (await x.AdminA.GetAsync("/api/v1/permissions")).Content.ReadAsStringAsync();
        foreach (var (area, action) in NewVerbs) Assert.Contains($"{area}", catalog, StringComparison.Ordinal);
        Assert.Contains("acknowledge_floor", catalog, StringComparison.Ordinal);
        Assert.Contains("templates", catalog, StringComparison.Ordinal);
        var res = await x.AdminA.PostAsync("/api/v1/roles", new { name = "Custom safety lead " + Hex(6), description = "QA new verbs", sessionTimeoutOverrideMinutes = (int?)null,
            permissions = NewVerbs.Select(v => $"{v.Area}.{v.Action}").ToArray(), rowVersion = (int?)null });
        await R9Calc.OkAsync(res, "a custom role holding the four new permissions");
    }

    [Fact] // SAF-24-AC3 annotated by F537 (S22, RS-15): no baseline role (Administrator and Auditor included) holds any of the four after provisioning, nor after TenantBaselineUpgrades runs again
    public async Task SAF24_AC3_F537_GivenBaselineRoles_WhenProvisionedAndUpgraded_ThenNoneHoldsTheNewVerbs()
    {
        var x = await R12Pack.OrgAsync(fx, "rt-base", Mar15);
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            foreach (var (area, action) in NewVerbs)
                Assert.True(await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM platform.permission WHERE area = @a AND action = @v", ("a", area), ("v", action)) == 1,
                    $"detector control: {area}.{action} is in the catalog");
        }

        const string held = """
            SELECT coalesce(string_agg(r.name || ':' || p.area || '.' || p.action, ', '), '') FROM app.role_permission rp
            JOIN app.role r ON r.id = rp.role_id JOIN platform.permission p ON p.id = rp.permission_id
            WHERE r.baseline AND rp.effective_to IS NULL AND (p.area, p.action) IN (('pack_records','approve'), ('permits','administer'), ('permits','templates'), ('retention','acknowledge_floor'))
            """;
        Assert.Equal(string.Empty, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, held)));
        await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(x.Org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync(CancellationToken.None));
        Assert.Equal(string.Empty, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, held)));
        Assert.True(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.role WHERE baseline AND name = 'Administrator'")) == 1, "detector control: the Administrator role exists");
    }

    // ============================================================================ AC4 templates

    private sealed record Plant(Ext E, Guid TechnicianRole, Guid LuisId, ApiClient Luis);

    /// <summary>The fixture organization with the shipped pack on at South and technician Luis Ortega (baseline Technician, South and Main).</summary>
    private async Task<Plant> PlantAsync(string key)
    {
        var e = await FixtureOrgAsync(fx, "rt-" + key, Mar15);
        await ShippedOnAsync(fx, e.X);
        var techRole = await fx.RoleIdAsync(e.X.Org, BaselineRoles.Technician);
        var (luisId, luis) = await RoleUserAsync(fx, e.X, techRole, "Luis", e.X.South, e.X.Main);
        return new Plant(e, techRole, luisId, luis);
    }

    [Fact] // S22 / E6: GET /role-templates lists the shipped templates with their grants (the Authorized Employee and the Safety Coordinator, per site)
    public async Task SAF24_GivenShippedPack_WhenTemplatesListed_ThenCodesAndGrants()
    {
        var p = await PlantAsync("list");
        var items = await TemplatesAsync(p.E.X.AdminA);
        var auth = Assert.Single(items, t => R9Calc.S(t, "code") == "authorized_employee");
        Assert.Equal("Authorized Employee", R9Calc.S(auth, "label"));
        Assert.Contains("\"create\"", auth["grants"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Single(items, t => R9Calc.S(t, "code") == "safety_coordinator");
        var viewerRole = await Wrenchwell.Tests.Integration.Run2.CustodyQa.CustomRoleAsync(p.E.X.AdminA, "Pack viewer", "pack_records.view");
        var (_, noRoles) = await RoleUserAsync(fx, p.E.X, viewerRole, "Nora", p.E.X.South);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRoles.GetAsync(RoleTemplates)).StatusCode); // roles.view
    }

    [Fact] // SAF-24-AC4 / S22: Dana (administrator) instantiates Authorized Employee for Luis at Plant 1 with the reason: a role row with template_code and the template's grants, one assignment limited to Plant 1 with the reason, access.roletemplate.instantiated naming template, person, site and reason
    public async Task SAF24_AC4_GivenTemplate_WhenInstantiated_ThenRoleAssignmentAndAudit()
    {
        var p = await PlantAsync("inst");
        var made = await CreatedAsync(await InstantiateAsync(p.E.X.AdminA, "authorized_employee", p.LuisId, p.E.X.South), "instantiate for Luis at Plant 1");
        var role = R9Calc.G(made, "roleId") ?? Guid.Empty;
        Assert.Equal(1L, await fx.CountAsync(p.E.X.Org, "SELECT count(*) FROM app.role WHERE id = @r AND template_code = 'authorized_employee' AND NOT baseline", ("r", role)));
        Assert.Equal(4L, await fx.CountAsync(p.E.X.Org, """
            SELECT count(*) FROM app.role_permission rp JOIN platform.permission pm ON pm.id = rp.permission_id
            WHERE rp.role_id = @r AND rp.effective_to IS NULL AND pm.area = 'pack_records' AND pm.action IN ('view', 'create', 'edit', 'sign')
            """, ("r", role)));
        Assert.Equal(1L, await fx.CountAsync(p.E.X.Org, """
            SELECT count(*) FROM app.role_assignment a JOIN app.site_scope s ON s.id = a.site_scope_id
            WHERE a.role_id = @r AND a.user_id = @u AND NOT s.applies_to_all AND a.grant_reason = 'Authorized on LOTO-PRESS-3 on 2027-03-15'
              AND (SELECT array_agg(site_id) FROM app.site_scope_site ss WHERE ss.site_scope_id = s.id) = ARRAY[@site]::uuid[]
            """, ("r", role), ("u", p.LuisId), ("site", p.E.X.South)));
        var text = await R2Pack.AuditTextAsync(fx, p.E.X.Org, TemplateInstantiated);
        foreach (var t in new[] { "authorized_employee", p.LuisId.ToString(), p.E.X.South.ToString(), "Authorized on LOTO-PRESS-3 on 2027-03-15" }) Assert.Contains(t, text, StringComparison.Ordinal);
        Assert.Contains(await TemplatesAsync(p.E.X.AdminA), t => R9Calc.S(t, "code") == "authorized_employee" && t["instances"]!.ToJsonString().Contains(p.LuisId.ToString(), StringComparison.Ordinal));
    }

    [Fact] // SAF-24-AC4 / S22 conservative: baseline Technician Luis has no pack_records verbs; through his Authorized Employee instance at Plant 1 he creates a restricted record and adds an entry there (201), gets 403 template_required on the coordinator-only type, and 404 at Plant 2 (outside the instance's site)
    public async Task SAF24_AC4_GivenInstanceAtPlant1_WhenLuisWorks_ThenOnlyListedTypesAtPlant1()
    {
        var p = await PlantAsync("luis");
        var before = await CreateClaimAsync(p.Luis, p.E, "DEV-0", new() { ["note"] = "Before the template" }, type: p.E.Restricted);
        Assert.True(before.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"baseline Technician has no pack_records verb: {(int)before.StatusCode}");
        await CreatedAsync(await InstantiateAsync(p.E.X.AdminA, "authorized_employee", p.LuisId, p.E.X.South), "instantiate");

        var rec = R9Calc.Id(await R9Calc.OkAsync(await CreateClaimAsync(p.Luis, p.E, "DEV-1", new() { ["note"] = "Lockout on Press 3" }, type: p.E.Restricted), "Luis creates at Plant 1"));
        await CreatedAsync(await EntryAsync(p.Luis, rec, EntryBody("device", new() { ["tag"] = "LOCK-17" }, Now.AddMinutes(-5))), "Luis adds his device entry");
        await R9Calc.RefusedAsync(await CreateClaimAsync(p.Luis, p.E, "COORD-1", new() { ["note"] = "Coordinator only" }, type: p.E.Coordinated), 403, TemplateRequired, null,
            "a type listing another template");
        var unknownType = await NotFoundAsync(await CreateClaimAsync(p.Luis, p.E, "DEV-X", new() { ["note"] = "No such type" }, site: p.E.X.Main, type: p.E.Pack + "_no_such_type"), "unknown type at Plant 2");
        Assert.Equal(unknownType, await NotFoundAsync(await CreateClaimAsync(p.Luis, p.E, "DEV-2", new() { ["note"] = "At Plant 2" }, site: p.E.X.Main, type: p.E.Restricted), "Luis at Plant 2"));
        Assert.Equal(0L, await fx.CountAsync(p.E.X.Org, "SELECT count(*) FROM app.pack_record WHERE title IN ('DEV-0', 'COORD-1', 'DEV-2')"));
    }

    [Fact] // SAF-24-AC4 / S22: the template restriction is checked on entries too: Marcus (a plain role with every pack_records verb, no template) adding an entry to Luis's restricted record is 403 template_required
    public async Task SAF24_AC4_GivenRestrictedRecord_WhenPlainRoleAddsEntry_Then403TemplateRequired()
    {
        var p = await PlantAsync("entry");
        await CreatedAsync(await InstantiateAsync(p.E.X.AdminA, "authorized_employee", p.LuisId, p.E.X.South), "instantiate");
        var rec = R9Calc.Id(await R9Calc.OkAsync(await CreateClaimAsync(p.Luis, p.E, "DEV-1", new() { ["note"] = "Lockout on Press 3" }, type: p.E.Restricted), "Luis creates"));
        await R9Calc.RefusedAsync(await EntryAsync(p.E.Marcus.Client, rec, EntryBody("device", new() { ["tag"] = "LOCK-99" }, Now.AddMinutes(-5))), 403, TemplateRequired, null, "Marcus adds an entry");
        Assert.Equal(0L, await fx.CountAsync(p.E.X.Org, "SELECT count(*) FROM app.pack_record_entry WHERE pack_record_id = @r", ("r", rec)));
    }

    [Fact] // E6 / checklist floor: an unknown template, an unknown user, a site of another organization: the unknown-id 404; a reason of 2 characters or blank: 422; a caller without roles.administer (Marcus): 403; nothing written
    public async Task SAF24_GivenBadInstantiation_WhenPosted_ThenRefusedAndNothingWritten()
    {
        var b = await R12Pack.OrgAsync(fx, "rt-bad-b", Mar15);
        var p = await PlantAsync("bad");
        await NotFoundAsync(await InstantiateAsync(p.E.X.AdminA, "no_such_template", p.LuisId, p.E.X.South), "unknown template");
        await NotFoundAsync(await InstantiateAsync(p.E.X.AdminA, "authorized_employee", Guid.CreateVersion7(), p.E.X.South), "unknown user");
        await NotFoundAsync(await InstantiateAsync(p.E.X.AdminA, "authorized_employee", p.LuisId, b.South), "a site of another organization");
        foreach (var reason in new[] { "ab", "   ", null })
            await R9Calc.RefusedAsync(await InstantiateAsync(p.E.X.AdminA, "authorized_employee", p.LuisId, p.E.X.South, reason), 422, null, null, $"reason \"{reason}\"");
        Assert.Equal(HttpStatusCode.Forbidden, (await InstantiateAsync(p.E.Marcus.Client, "authorized_employee", p.LuisId, p.E.X.South)).StatusCode);
        Assert.Equal(0L, await fx.CountAsync(p.E.X.Org, "SELECT count(*) FROM app.role WHERE template_code IS NOT NULL"));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, p.E.X.Org, TemplateInstantiated));
    }

    // ============================================================================ AC5

    [Fact] // SAF-24-AC5 / A10: Bravo's administrator lists templates and sees no Alpha instance; instantiating for an Alpha user id answers the unknown-user 404; NC1 Alpha's administrator lists Luis's instance; NC2 Alpha instantiates (201)
    public async Task SAF24_AC5_GivenAlphaInstances_WhenBravoListsAndInstantiates_ThenOwnOnlyAnd404()
    {
        var b = await R12Pack.OrgAsync(fx, "rt-iso-b", Mar15);
        await ShippedOnAsync(fx, b);
        var p = await PlantAsync("iso");
        await CreatedAsync(await InstantiateAsync(p.E.X.AdminA, "authorized_employee", p.LuisId, p.E.X.South), "NC2: Alpha instantiates for Luis");
        Assert.Contains(await TemplatesAsync(p.E.X.AdminA), t => t["instances"]!.ToJsonString().Contains(p.LuisId.ToString(), StringComparison.Ordinal)); // NC1
        Assert.DoesNotContain(await TemplatesAsync(b.AdminA), t => (t["instances"]?.ToJsonString() ?? string.Empty).Contains(p.LuisId.ToString(), StringComparison.Ordinal));
        var unknown = await NotFoundAsync(await InstantiateAsync(b.AdminA, "authorized_employee", Guid.CreateVersion7(), b.South), "Bravo: unknown user");
        Assert.Equal(unknown, await NotFoundAsync(await InstantiateAsync(b.AdminA, "authorized_employee", p.LuisId, b.South), "Bravo: Alpha's user id"));
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.role WHERE template_code IS NOT NULL"));
    }

    // ============================================================================ AC6 and replay

    [Fact] // SAF-24-AC6 / RS audit: with access.roletemplate.instantiated refused at the database the instantiation fails and leaves no role and no assignment; once allowed it succeeds
    public async Task SAF24_AC6_GivenAuditFailure_WhenInstantiating_ThenNoRoleNoAssignment()
    {
        var p = await PlantAsync("atx");
        var res = await R9Calc.WithAuditRefusedAsync(fx, p.E.X.Org, TemplateInstantiated, () => InstantiateAsync(p.E.X.AdminA, "authorized_employee", p.LuisId, p.E.X.South));
        Assert.False(res.IsSuccessStatusCode, $"fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(p.E.X.Org, "SELECT count(*) FROM app.role WHERE template_code IS NOT NULL"));
        Assert.Equal(0L, await fx.CountAsync(p.E.X.Org, "SELECT count(*) FROM app.role_assignment a JOIN app.role r ON r.id = a.role_id WHERE r.template_code IS NOT NULL"));
        await CreatedAsync(await InstantiateAsync(p.E.X.AdminA, "authorized_employee", p.LuisId, p.E.X.South), "control: once the audit is allowed");
    }

    [Fact] // A1 replay and concurrency: the same request replayed with its operation id answers the same role (one role, one assignment); two administrators instantiating the same template for Luis at Plant 1 at once leave one role and one assignment (the other answer 409)
    public async Task SAF24_GivenReplayAndConcurrentInstantiation_ThenOneRoleOneAssignment()
    {
        var p = await PlantAsync("race");
        var op = Guid.NewGuid().ToString();
        var first = await CreatedAsync(await InstantiateAsync(p.E.X.AdminA, "authorized_employee", p.LuisId, p.E.X.South, op: op), "first");
        var replay = await CreatedAsync(await InstantiateAsync(p.E.X.AdminA, "authorized_employee", p.LuisId, p.E.X.South, op: op), "replay with the same operation id");
        Assert.Equal(R9Calc.G(first, "roleId"), R9Calc.G(replay, "roleId"));
        Assert.Equal(1L, await fx.CountAsync(p.E.X.Org, "SELECT count(*) FROM app.role WHERE template_code = 'authorized_employee'"));

        var (danaId, _) = await RoleUserAsync(fx, p.E.X, p.TechnicianRole, "Dana", p.E.X.South);
        var both = await Task.WhenAll(InstantiateAsync(p.E.X.AdminA, "safety_coordinator", danaId, p.E.X.South), InstantiateAsync(p.E.X.AdminB, "safety_coordinator", danaId, p.E.X.South));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(HttpStatusCode.Conflict, both.Single(r => !r.IsSuccessStatusCode).StatusCode);
        Assert.Equal(1L, await fx.CountAsync(p.E.X.Org, "SELECT count(*) FROM app.role r JOIN app.role_assignment a ON a.role_id = r.id WHERE r.template_code = 'safety_coordinator' AND a.user_id = @u",
            ("u", danaId)));
    }

    [Fact] // S22 / F575: the Safety Coordinator template's grants are real permissions: an instance holds pack_records.approve, documents.approve, permits.templates and retention.acknowledge_floor at its site only
    public async Task SAF24_GivenCoordinatorTemplate_WhenInstantiated_ThenNewVerbsAtThatSiteOnly()
    {
        var p = await PlantAsync("coord");
        var role = R9Calc.G(await CreatedAsync(await InstantiateAsync(p.E.X.AdminA, "safety_coordinator", p.LuisId, p.E.X.South), "coordinator for Luis at Plant 1"), "roleId") ?? Guid.Empty;
        var grants = await fx.AsAppAsync(p.E.X.Org, c => Sql.RowsAsync(c, """
            SELECT pm.area || '.' || pm.action FROM app.role_permission rp JOIN platform.permission pm ON pm.id = rp.permission_id WHERE rp.role_id = @r AND rp.effective_to IS NULL ORDER BY 1
            """, ("r", role)));
        foreach (var g in new[] { "pack_records.approve", "documents.approve", "permits.templates", "retention.acknowledge_floor" }) Assert.Contains(g, grants);
        Assert.Equal(1L, await fx.CountAsync(p.E.X.Org, """
            SELECT count(*) FROM app.role_assignment a JOIN app.site_scope s ON s.id = a.site_scope_id
            WHERE a.role_id = @r AND NOT s.applies_to_all AND (SELECT count(*) FROM app.site_scope_site ss WHERE ss.site_scope_id = s.id) = 1
            """, ("r", role)));
    }
}
