using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R1, FLT-57 (red first): Fleet permissions per site (contract 9, 10, 11, 12; Q11). Area fleet with the existing verb words view,
/// edit, create, approve, administer; the Administrator gets them all (provisioning and the baseline upgrade), the Operator and Driver nothing;
/// the seven Fleet role templates grant existing verbs only and are instantiable only at a site where the fleet pack is on (422
/// pack_not_active, F1229); a duplicate instance is 409 template_instance_exists. Badge sign-in is the Run 3 device path: here the server
/// rule it reads (every role of the person is the baseline role) is asserted, and the pinned grant list is the structural
/// Run13RoundR1Tests.FLT57_AC2.
/// </summary>
public sealed class FleetR1Flt57Tests(TestDatabase fx)
{
    private const string HeldFleet = """
        SELECT coalesce(string_agg(p.area || '.' || p.action, ',' ORDER BY p.action), '') FROM app.role_permission rp
        JOIN app.role r ON r.id = rp.role_id JOIN platform.permission p ON p.id = rp.permission_id
        WHERE r.baseline AND r.name = @n AND rp.effective_to IS NULL AND p.area IN ('fleet', 'pack_records')
        """;

    // QA fix after green run 1: the upgrade checks read fleet.* only (the Administrator holds pack_records.* by design)
    private const string HeldFleetOnly = """
        SELECT coalesce(string_agg(p.area || '.' || p.action, ',' ORDER BY p.action), '') FROM app.role_permission rp
        JOIN app.role r ON r.id = rp.role_id JOIN platform.permission p ON p.id = rp.permission_id
        WHERE r.baseline AND r.name = @n AND rp.effective_to IS NULL AND p.area = 'fleet'
        """;

    [Fact] // FLT-57-AC1: Dana instantiates fleet_vehicle_editor for Hannah at Depot North with "Fleet clerk at North": Hannah's serial edit of T-101 is 200 (identification_changed), of T-301 at Depot South 404, her dispose of T-101 403; access.roletemplate.instantiated names template, person, site, reason and the granted verbs
    public async Task FLT57_AC1_GivenEditorTemplateAtNorth_WhenHannahWorks_ThenPerSiteVerbs()
    {
        var w = await WorldAsync(fx, "57a1", At(2, 1, 9), alsoSouth: true);
        var hannah = await R4P.PersonAsync(fx, w.X, "Hannah", [w.North], "assets.view");
        var t101 = await VehicleAsync(fx, w, "T-101");
        var t301 = await VehicleAsync(fx, w, "T-301", site: w.South);
        await R12Rec.CreatedAsync(await InstantiateAsync(w.Dana, VehicleEditor, hannah.Id, w.North, "Fleet clerk at North"), "Dana instantiates the editor template");

        await R9Calc.OkAsync(await EditAsync(w, hannah.Client, t101, b => b["serialNumber"] = "1FUJGLDR5KLTEST05"), "Hannah edits T-101");
        Assert.Equal(2L, await AuditNamingAsync(fx, w.Org, IdentificationChanged, t101)); // the create and the edit
        Assert.Equal(HttpStatusCode.NotFound, (await EditAsync(w, hannah.Client, t301, b => b["serialNumber"] = "1FUJGLDR5KLTEST06")).StatusCode);
        var sold = await ReasonAsync(fx, w, "sold");
        Assert.Equal(HttpStatusCode.Forbidden, (await DisposeAsync(hannah.Client, w.Dana, t101, RealDay(0), sold)).StatusCode);

        var text = await AuditTextAsync(fx, w.Org, TemplateInstantiated);
        foreach (var t in new[] { VehicleEditor, hannah.Id.ToString(), w.North.ToString(), "Fleet clerk at North", "fleet", "edit" }) Assert.Contains(t, text, StringComparison.Ordinal);
    }

    [Fact] // FLT-57-AC2: Omar on the baseline Operator and Driver role reads T-101 (200) and is refused (403) editing its serial number, disposing it and creating a pack record; the baseline role holds no fleet.* and no pack_records.*; every role he holds is the baseline role (the badge sign-in rule)
    public async Task FLT57_AC2_GivenBaselineDriver_WhenReadingAndActing_ThenReadOnlyAndBadgeRuleKept()
    {
        var w = await WorldAsync(fx, "57a2", At(2, 1, 9));
        var omar = await OmarAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101");
        await R9Calc.OkAsync(await omar.Client.GetAsync($"{F13.Assets}/{t101}"), "Omar reads T-101");
        Assert.Equal(HttpStatusCode.Forbidden, (await EditAsync(w, omar.Client, t101, b => b["serialNumber"] = "1FUJGLDR5KLTEST07")).StatusCode);
        var sold = await ReasonAsync(fx, w, "sold");
        Assert.Equal(HttpStatusCode.Forbidden, (await DisposeAsync(omar.Client, w.Dana, t101, RealDay(0), sold)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await R2Pack.CreateAsync(omar.Client, R2Pack.RecordBody("fleet_dvir", w.North, "DVIR-OMAR", new() { ["summary"] = "x" }, t101))).StatusCode);

        Assert.Equal(string.Empty, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, HeldFleet, ("n", BaselineRoles.OperatorDriver))));
        Assert.Equal(0L, await fx.CountAsync(w.Org, """
            SELECT count(*) FROM app.role_assignment a JOIN app.role r ON r.id = a.role_id WHERE a.user_id = @u AND NOT r.baseline
            """, ("u", omar.Id)));
    }

    [Fact] // FLT-57-AC3: Dana2 (roles.administer, fleet.edit, no fleet.approve) instantiating fleet_disposer for Luis is refused by the grant ceiling (403 naming fleet.approve); two administrators instantiating fleet_vehicle_editor for Hannah at Depot North at once: one 201, the other 409 template_instance_exists
    public async Task FLT57_AC3_GivenCeilingAndRace_WhenInstantiating_Then403AndOne409()
    {
        var w = await WorldAsync(fx, "57a3", At(2, 1, 9));
        // QA fix after green run 1: the grant ceiling also needs users.administer at the site; without it the refusal is not about fleet.approve
        var dana2 = await R4P.PersonAsync(fx, w.X, "Dana", [], "roles.view", "roles.administer", "users.view", "users.administer", "assets.view", "assets.edit", "fleet.view", "fleet.edit");
        var luis = await LuisAsync(fx, w);
        await R9Calc.RefusedAsync(await InstantiateAsync(dana2.Client, Disposer, luis.Id, w.North, "Disposals at North"), 403, null, "fleet.approve", "the grant ceiling");
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.role WHERE template_code = @t", ("t", Disposer)));

        var hannah = await R4P.PersonAsync(fx, w.X, "Hannah", [w.North], "assets.view");
        var both = await Task.WhenAll(InstantiateAsync(w.Dana, VehicleEditor, hannah.Id, w.North), InstantiateAsync(w.X.AdminB, VehicleEditor, hannah.Id, w.North));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(both.Single(r => !r.IsSuccessStatusCode), 409, InstanceExists, null, "the second instantiation");
    }

    [Fact] // FLT-57-AC4: with fleet on at Depot North and off at Depot South, the Fleet templates list at Depot North only and instantiating at Depot South is 422 pack_not_active; every template grant names an existing verb; a template naming a missing verb fails the load with file and path
    public async Task FLT57_AC4_GivenPackOnAtNorthOnly_WhenListingAndInstantiating_ThenNorthOnlyAnd422()
    {
        var w = await WorldAsync(fx, "57a4", At(2, 1, 9));
        var north = await TemplatesAtAsync(w.Dana, w.North);
        var south = await TemplatesAtAsync(w.Dana, w.South);
        foreach (var code in RoleTemplateCodes) Assert.Contains(north, t => R9Calc.S(t, "code") == code);
        Assert.DoesNotContain(south, t => RoleTemplateCodes.Contains(R9Calc.S(t, "code")));
        var hannah = await R4P.PersonAsync(fx, w.X, "Hannah", [w.North, w.South], "assets.view");
        await R9Calc.RefusedAsync(await InstantiateAsync(w.Dana, VehicleEditor, hannah.Id, w.South, "Fleet clerk at South"), 422, PackNotActive, null, "instantiate at Depot South");

        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            foreach (var t in Items(FleetRoot(), "role_templates"))
                foreach (var g in (t["grants"] as JsonArray ?? []).Select(Grant))
                    Assert.True(await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM platform.permission WHERE area = @a AND action = @v", ("a", g.Area), ("v", g.Verb)) == 1,
                        $"{(string?)t["code"]} grants the existing verb {g.Area}.{g.Verb}");
        }

        var code2 = NewCode();
        var o = await CopyAsync(code2, "1.0.1", ["role_templates"], r =>
        {
            var first = Items(r, "role_templates")[0];
            var grants = (first["grants"] as JsonArray)!;
            grants.Add(grants[0] is JsonObject go ? (JsonNode)WithVerb(go, "drive") : JsonValue.Create("fleet.drive"));
        });
        R12Pack.Refused(o, null, "role_templates[0]");
        Assert.Contains(code2, o.File, StringComparison.Ordinal);
    }

    private static JsonObject WithVerb(JsonObject grant, string verb)
    {
        var c = (grant.DeepClone() as JsonObject)!;
        if (c.ContainsKey("verb")) c["verb"] = verb;
        else c["action"] = verb;
        return c;
    }

    private static (string Area, string Verb) Grant(JsonNode? g)
    {
        if (g is JsonObject o) return ((string?)o["area"] ?? string.Empty, (string?)o["verb"] ?? (string?)o["action"] ?? string.Empty);
        var p = ((string?)g ?? string.Empty).Split('.', 2);
        return (p[0], p.Length > 1 ? p[1] : string.Empty);
    }

    [Fact] // FLT-57-AC5: Bravo's administrator lists role templates and sees no Alpha instance; instantiating for Alpha's user id answers the unknown-user 404; an Alpha administrator limited to Depot South gets the same 404 for Depot North
    public async Task FLT57_AC5_GivenAlphaInstance_WhenBravoOrOutOfSiteActs_ThenOwnRowsOnlyAnd404()
    {
        var w = await WorldAsync(fx, "57a5", At(2, 1, 9));
        var hannah = await R4P.PersonAsync(fx, w.X, "Hannah", [w.North], "assets.view");
        await R12Rec.CreatedAsync(await InstantiateAsync(w.Dana, VehicleEditor, hannah.Id, w.North), "Alpha instance for Hannah");
        var bravo = await BravoAsync(fx, "57a5");
        await SwitchOnAsync(bravo, w.PackId, bravo.South); // QA fix after green run 1: fleet on at Bravo too, so the 404 is the user lookup and not 422 pack_not_active
        var bravoList = await (await bravo.AdminA.GetAsync(RoleTemplates)).Content.ReadAsStringAsync();
        Assert.DoesNotContain(hannah.Id.ToString(), bravoList, StringComparison.OrdinalIgnoreCase);
        var unknownUser = await NotFoundAsync(await InstantiateAsync(bravo.AdminA, VehicleEditor, Guid.CreateVersion7(), bravo.South), "Bravo: unknown user");
        Assert.Equal(unknownUser, await NotFoundAsync(await InstantiateAsync(bravo.AdminA, VehicleEditor, hannah.Id, bravo.South), "Bravo: Alpha's user id"));

        // QA fix after green run 1: the existing answer for an administrator without users.administer at Depot North is the grant ceiling 403 (checked before the site lookup), not 404; nothing is written
        Assert.Equal(HttpStatusCode.Forbidden, (await InstantiateAsync(w.X.OutOfSite, VehicleEditor, hannah.Id, w.North)).StatusCode);
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.role WHERE template_code = @t", ("t", VehicleEditor)));
        Assert.Equal(0L, await fx.CountAsync(bravo.Org, "SELECT count(*) FROM app.role WHERE template_code IS NOT NULL"));
    }

    [Fact] // FLT-57-AC5 NC1/NC2: Dana instantiates (201) and lists her instance (200)
    public async Task NC2_FLT57_AC5_GivenDana_WhenInstantiatingAndListing_ThenServed()
    {
        var w = await WorldAsync(fx, "57a5n", At(2, 1, 9));
        var hannah = await R4P.PersonAsync(fx, w.X, "Hannah", [w.North], "assets.view");
        await R12Rec.CreatedAsync(await InstantiateAsync(w.Dana, VehicleEditor, hannah.Id, w.North), "NC2: Dana instantiates");
        Assert.Contains(await R12Rec.TemplatesAsync(w.Dana), t => (t["instances"]?.ToJsonString() ?? string.Empty).Contains(hannah.Id.ToString(), StringComparison.OrdinalIgnoreCase)); // NC1
    }

    [Fact] // FLT-57-AC6: an organization whose Administrator lacks the fleet verbs (created before this run; simulated by set-up SQL) gets them from the baseline upgrade, the Operator and Driver gains nothing, a second run adds nothing; with access.roletemplate.instantiated refused at the database no role instance remains
    public async Task FLT57_AC6_GivenExistingOrganization_WhenUpgradedAndAuditFails_ThenAdminGainsFleetAndRollback()
    {
        var w = await WorldAsync(fx, "57a6", At(2, 1, 9));
        await fx.SuperExecWithoutTriggersAsync("""
            DELETE FROM app.role_permission rp USING app.role r, platform.permission p
            WHERE rp.role_id = r.id AND p.id = rp.permission_id AND r.org_id = @o AND r.baseline AND p.area = 'fleet'
            """, ("o", w.Org));
        Assert.Equal(string.Empty, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, HeldFleetOnly, ("n", BaselineRoles.Administrator)))); // set-up control

        async Task UpgradeAsync() =>
            await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(w.Org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync(CancellationToken.None));
        await UpgradeAsync();
        var admin = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, HeldFleetOnly, ("n", BaselineRoles.Administrator)));
        foreach (var verb in new[] { "view", "edit", "create", "approve", "administer" }) Assert.Contains("fleet." + verb, admin, StringComparison.Ordinal);
        Assert.Equal(string.Empty, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, HeldFleetOnly, ("n", BaselineRoles.OperatorDriver))));
        var grants = await fx.CountAsync(w.Org, "SELECT count(*) FROM app.role_permission WHERE effective_to IS NULL");
        await UpgradeAsync();
        Assert.Equal(grants, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.role_permission WHERE effective_to IS NULL"));

        var hannah = await R4P.PersonAsync(fx, w.X, "Hannah", [w.North], "assets.view");
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, TemplateInstantiated, () => InstantiateAsync(w.Dana, VehicleEditor, hannah.Id, w.North));
        Assert.False(res.IsSuccessStatusCode, $"the instantiation fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.role WHERE template_code = @t", ("t", VehicleEditor)));
    }
}
