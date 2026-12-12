using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// PLT-16 AC4 (no self-grant), R6d finding D81: editing a role the editor holds (directly or through a team) must not add
/// permissions to it; that would widen the editor's own access. Narrowing stays allowed; another administrator may widen it.
/// </summary>
public sealed class RoleSelfWidenTests(TestDatabase fx)
{
    [Fact]
    public async Task PLT16_AC4_GivenEditorHoldsRole_WhenAddingPermissionsToIt_ThenRefusedAndUnchanged()
    {
        var o = await R2.OrgAsync(fx, "role-self-widen");
        var admin = await fx.AdminAsync(o);
        var admin2 = await fx.Admin2Async(o);
        var created = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/roles", new { name = "Self wideners", description = (string?)null, sessionTimeoutOverrideMinutes = (int?)null, permissions = new[] { "assets.view" }, rowVersion = (int?)null }));
        var roleId = (string)created["id"]!;
        await R2.OkJsonAsync(await admin2.PostAsync($"/api/v1/users/{o.Org.AdminId}/role-assignments", new { roleId, allSites = true, siteIds = (Guid[]?)null, reason = "Holds the role for the test" }));

        var role = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/roles/{roleId}"));
        var rv = (int)role["rowVersion"]!;
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.PutAsync($"/api/v1/roles/{roleId}", new { name = "Self wideners", description = (string?)null, sessionTimeoutOverrideMinutes = (int?)null, permissions = new[] { "assets.view", "assets.edit" }, rowVersion = rv }));
        const string live = "SELECT count(*) FROM app.role_permission WHERE role_id = @r AND effective_to IS NULL";
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, live, ("r", Guid.Parse(roleId))));

        // control: an administrator who does not hold the role may widen it
        await R2.OkJsonAsync(await admin2.PutAsync($"/api/v1/roles/{roleId}", new { name = "Self wideners", description = (string?)null, sessionTimeoutOverrideMinutes = (int?)null, permissions = new[] { "assets.view", "assets.edit" }, rowVersion = rv }));
        Assert.Equal(2L, await fx.CountAsync(o.Org.OrgId, live, ("r", Guid.Parse(roleId))));
    }
}
