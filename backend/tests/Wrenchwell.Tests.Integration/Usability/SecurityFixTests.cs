using System.Net;
using System.Text.Json;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// UX1 Gate 4 (Developer): the fixes of the Compliance/Security Engineer's findings, each red on the code before the fix.
/// CSE-UX1-02: other people's import drafts need imports.administer on all sites (a site-limited administrator neither
/// lists nor discards them). CSE-UX1-03: at most 40 saved-filter lists per person. CSE-UX1-09: names with invisible or
/// direction-changing characters are refused (saved filter names, the name given at invitation acceptance).
/// </summary>
public sealed class SecurityFixTests(TestDatabase fx)
{
    [Fact]
    public async Task OtherDrafts_GivenImportsAdministerOnOneSiteOnly_WhenListingOrDiscarding_ThenRefused()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1-cse02");
        var draft = await UxB.StageDraftAsync(d, "CSE02");
        var role = await Ux.RoleAsync(d.Owner, "Site import admin " + Ux.Short(), "imports.view", "imports.administer");
        var (_, siteAdmin) = await Ux.PersonWithRoleAsync(fx, d.O.Org, "Sid Siteadmin", role, [d.O.Org.SiteId]);

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await siteAdmin.GetAsync("/api/v1/imports/drafts/others"));
        var res = await UxB.DiscardAsync(siteAdmin, draft, await fx.StoredRowVersionAsync(draft));
        Assert.True(res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"site-limited discard: {(int)res.StatusCode}");
        Assert.Equal("validated", (await fx.StoredDiscardAsync(draft)).Status);

        // control: the all-sites administrator still sees and may discard it
        Assert.Contains((await R2.OkJsonAsync(await d.Admin2.GetAsync("/api/v1/imports/drafts/others")))["items"]!.AsArray(), i => (string)i!["id"]! == draft.ToString());
    }

    [Fact]
    public async Task SavedFilters_GivenFortyLists_WhenSavingAnotherList_ThenRefusedButExistingListsStillChange()
    {
        var (_, c) = await Ux.PersonAsync(fx, fx.Alpha, "Fifi Forty", Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Technician);
        var one = JsonSerializer.Serialize(new[] { new { name = "One", filters = new Dictionary<string, string>() } });
        long? v0 = null;
        for (var i = 0; i < 40; i++)
        {
            var v = await Ux.SetPrefAsync(c, $"filters.list-{i}", one);
            if (i == 0) v0 = v;
        }

        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await Ux.PutPrefRawAsync(c, "filters.list-40", one, null));
        await Ux.SetPrefAsync(c, "filters.list-0", "[]", v0); // an existing list can still be changed
        await Ux.SetPrefAsync(c, "view.theme", "\"dark\""); // other keys are not counted
    }

    [Theory]
    [InlineData("Bad‮eman")] // right-to-left override
    [InlineData("Zero​width")]
    [InlineData("C1\u0085control")]
    public async Task Names_GivenInvisibleOrDirectionCharacters_WhenSaved_ThenRefused(string name)
    {
        var (_, c) = await Ux.CachedPersonAsync(fx, fx.Alpha, "ux1-cse09", "Nina Names", Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Technician);
        var body = JsonSerializer.Serialize(new[] { new { name, filters = new Dictionary<string, string>() } });
        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await Ux.PutPrefRawAsync(c, "filters.cse-09", body, null));

        var o = await R2.OrgAsync(fx, "ux1-cse09-inv-" + ((int)name[^5] % 97));
        var admin = await fx.AdminAsync(o);
        var role = await fx.RoleIdAsync(o.Org.OrgId, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Technician);
        var created = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users", new { fullName = "Ivo Invited", email = $"ivo.{Ux.Short()}@{o.Org.Code}.test", roleId = role, allSites = true }));
        var token = LinkTokens.Of((string)created["acceptPath"]!);
        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await new ApiClient(fx.Api).PostAsync($"/api/v1/auth/invitations/{token}", new { password = fx.Password, fullName = name }));
    }
}
