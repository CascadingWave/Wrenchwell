using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Config;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Config;

/// <summary>Pack switches per organization and site, and pack content (PLT-12), round R3.</summary>
public sealed class PackSwitchTests(TestDatabase fx)
{
    private static Task<JsonObject> Ok(HttpResponseMessage res) => R2.OkJsonAsync(res);

    private static async Task<JsonObject> PackAsync(ApiClient admin, string code) =>
        (await R2.OkArrayAsync(await admin.GetAsync("/api/v1/packs/switches"))).Select(p => p!.AsObject()).Single(p => (string?)p["code"] == code);

    private static bool EffectiveAt(JsonObject pack, Guid site) => (bool)pack["sites"]!.AsArray().Single(s => (string?)s!["siteId"] == site.ToString())!["effective"]!;

    [Fact] // PLT-12 unit: the effective-pack resolver - site override wins, otherwise the organization switch, nothing is off
    public void PLT12_GivenSwitchStates_WhenResolving_ThenSiteOverrideWins()
    {
        Assert.True(PackSwitchService.Effective("on", null));
        Assert.False(PackSwitchService.Effective("on", "off"));
        Assert.True(PackSwitchService.Effective("off", "on"));
        Assert.False(PackSwitchService.Effective(null, null));
        Assert.True(PackSwitchService.Effective(null, "on"));
    }

    [Fact] // PLT-12 AC1 + AC2: the organization switch cascades to every site; a site override wins for that site only
    public async Task PLT12_AC1_AC2_GivenOrganizationOnAndOneSiteOff_WhenViewed_ThenOnlyThatSiteIsOff()
    {
        var o = await R2.OrgAsync(fx, "packs-cascade");
        var admin = await fx.AdminAsync(o);
        var site2 = await fx.CreateSiteAsync(o.Org.OrgId, "Riverside Depot", "RD2");
        var site3 = await fx.CreateSiteAsync(o.Org.OrgId, "Harbor Annex", "HA4");
        // Run 15 R5 (disclosed amendment, F1674): food now ships content (food.pack.json, R5), so the contentless pack of this test is a probe pack
        // registered here with no content version (the R7FixTests / R2PackSupport pattern: an owner insert of the platform.pack row)
        var probe = "qa_probe_" + Guid.NewGuid().ToString("N")[..8];
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            await Sql.ExecAsync(owner, """
                INSERT INTO platform.pack (id, code, name, installed_version, status, created_by, updated_by)
                SELECT uuidv7(), @c, @n, '1', 'installed', @a, @a WHERE NOT EXISTS (SELECT 1 FROM platform.pack WHERE code = @c)
                """, ("c", probe), ("n", "QA probe pack " + probe), ("a", Wrenchwell.SharedKernel.SystemActor.Id));
        }

        var food = await PackAsync(admin, probe);
        Assert.Equal("off", (string?)food["organizationState"]);
        Assert.False((bool)food["hasContent"]!);
        var id = (string)food["packId"]!;

        food = await Ok(await admin.PostAsync($"/api/v1/packs/{id}/switch", new { scope = "organization", siteId = (Guid?)null, state = "on", reason = "Food lines start in November" }));
        foreach (var s in new[] { o.Org.SiteId, site2, site3 }) Assert.True(EffectiveAt(food, s)); // AC1
        Assert.True(await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<IPackSwitches>().IsActiveAsync(probe, site2)));

        food = await Ok(await admin.PostAsync($"/api/v1/packs/{id}/switch", new { scope = "site", siteId = site2, state = "off", reason = "Depot handles no food" }));
        Assert.False(EffectiveAt(food, site2)); // AC2: off for that site only
        Assert.True(EffectiveAt(food, o.Org.SiteId));
        Assert.True(EffectiveAt(food, site3));
        Assert.Equal("on", (string?)food["organizationState"]);
        Assert.False(await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<IPackSwitches>().IsActiveAsync(probe, site2)));
        Assert.True(await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<IPackSwitches>().IsActiveAsync(probe, site3)));

        // removing the override returns the site to the organization switch
        food = await Ok(await admin.PostAsync($"/api/v1/packs/{id}/switch", new { scope = "site", siteId = site2, state = "inherit", reason = "Depot now ships food" }));
        Assert.True(EffectiveAt(food, site2));
    }

    [Fact] // PLT-12 AC3: switching off with a reason is audited and keeps every row (history); without a reason it is refused and nothing changes
    public async Task PLT12_AC3_GivenPackTurnedOff_WhenAudited_ThenReasonKeptHistoryKeptAndNoReasonRefused()
    {
        var o = await R2.OrgAsync(fx, "packs-off");
        var admin = await fx.AdminAsync(o);
        var safety = await PackAsync(admin, "safety");
        var id = (string)safety["packId"]!;
        await Ok(await admin.PostAsync($"/api/v1/packs/{id}/switch", new { scope = "organization", state = "on", reason = "Safety programme" }));

        var noReason = await admin.PostAsync($"/api/v1/packs/{id}/switch", new { scope = "organization", state = "off", reason = "  " });
        await R2.AssertStatusAsync((HttpStatusCode)422, noReason);
        Assert.NotNull((await ApiClient.JsonAsync(noReason))["errors"]!["reason"]);
        Assert.Equal("on", (string?)(await PackAsync(admin, "safety"))["organizationState"]);

        var off = await Ok(await admin.PostAsync($"/api/v1/packs/{id}/switch", new { scope = "organization", state = "off", reason = "Programme moved to the corporate system" }));
        Assert.Equal("off", (string?)off["organizationState"]);
        // nothing is deleted: both switch rows remain, the earlier one closed
        var rows = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT state, (effective_to IS NULL)::text FROM app.pack_switch WHERE pack_id = @p ORDER BY effective_from", ("p", Guid.Parse(id))));
        Assert.Equal(["on|false", "off|true"], rows);
        var audit = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT reason FROM audit.audit_event WHERE action = 'pack_switch.changed' AND entity_id = @p ORDER BY seq", ("p", Guid.Parse(id))));
        Assert.Equal(["Safety programme", "Programme moved to the corporate system"], audit);
        var log = (await Ok(await admin.GetAsync("/api/v1/config-changes?itemType=pack_switch")))["items"]!.AsArray();
        Assert.Contains(log, e => (string?)e!["note"] == "Programme moved to the corporate system" && ((string)e["summary"]!).Contains("turned off", StringComparison.Ordinal));
        // the application role cannot delete switch history
        Assert.Equal("42501", (await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "DELETE FROM app.pack_switch WHERE pack_id = @p", ("p", Guid.Parse(id))))).SqlState);
    }

    [Fact] // PLT-12 AC5 (and PLT-37 AC7): a pack with no content installed shows an empty content list, not an error
    public async Task PLT12_AC5_GivenPackWithoutContent_WhenContentOpens_ThenEmptyNotError()
    {
        var o = await R2.OrgAsync(fx, "packs-content");
        var admin = await fx.AdminAsync(o);
        var content = await R2.OkArrayAsync(await admin.GetAsync("/api/v1/packs/content"));
        foreach (var code in new[] { "safety", "food", "regulated_records", "fleet", "hvac_refrigerant", "healthcare" })
        {
            var p = content.Select(x => x!.AsObject()).Single(x => (string?)x["code"] == code);
            // Developer (Run 14, F1396 then F1403, disclosed): other test classes load content into the shared platform tables (shipped
            // hvac_refrigerant, and copies under a shipped code), so which pack has versions depends on test order; the AC is checked against the
            // database at read time: the listed versions are exactly the pack's installed versions, and a pack with none lists none (not an error)
            var versions = p["versions"]!.AsArray();
            var installed = await fx.CountAsync(o.Org.OrgId,
                "SELECT count(*) FROM platform.pack_content_version v JOIN platform.pack k ON k.id = v.pack_id WHERE k.code = @c", ("c", code));
            Assert.Equal(installed, versions.Count);
            if (installed == 0) Assert.Empty(versions);
            Assert.False((bool)p["activeForOrganization"]!);
        }
    }

    [Fact] // PLT-12 AC6: A's administrator changing B's switches by id (B's site) gets 404 and nothing changes; a technician gets 403
    public async Task PLT12_AC6_GivenOrganizationBSite_WhenAdminASwitches_Then404()
    {
        var a = await R2.OrgAsync(fx, "packs-iso-a");
        var b = await R2.OrgAsync(fx, "packs-iso-b");
        var adminA = await fx.AdminAsync(a);
        var adminB = await fx.AdminAsync(b);
        var fleet = await PackAsync(adminA, "fleet");
        var res = await adminA.PostAsync($"/api/v1/packs/{(string)fleet["packId"]!}/switch", new { scope = "site", siteId = b.Org.SiteId, state = "on", reason = "cross-organization attempt" });
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, res);
        Assert.Equal(0L, await fx.AsAppAsync(b.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.pack_switch")));
        Assert.False(EffectiveAt(await PackAsync(adminB, "fleet"), b.Org.SiteId));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await adminA.PostAsync($"/api/v1/packs/{Guid.CreateVersion7()}/switch", new { scope = "organization", state = "on", reason = "unknown pack" }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await (await fx.TechAsync(a)).PostAsync($"/api/v1/packs/{(string)fleet["packId"]!}/switch", new { scope = "organization", state = "on", reason = "tech" }));
    }
}
