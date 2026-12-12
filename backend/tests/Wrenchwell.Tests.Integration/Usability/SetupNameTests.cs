using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// UX1 Round B (Developer; Standard 10.9 first-time setup step 1 "Set name and password"): the invited person may correct
/// their own name when accepting; the change is audited; an invalid name is refused before anything is stored; a request
/// without a name keeps the invited name (Run 1 clients).
/// </summary>
public sealed class SetupNameTests(TestDatabase fx)
{
    private async Task<(Guid UserId, string Token)> InviteAsync(ApprovalOrg o, ApiClient admin, string name)
    {
        var role = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Technician);
        var created = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users", new { fullName = name, email = $"setup.{Ux.Short()}@{o.Org.Code}.test", roleId = role, allSites = true }));
        return (Guid.Parse((string)created["userId"]!), LinkTokens.Of((string)created["acceptPath"]!));
    }

    private Task<string> NameAsync(ApprovalOrg o, Guid user) =>
        fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT full_name FROM app.app_user WHERE id = @u", ("u", user)));

    [Fact]
    public async Task AcceptInvitation_GivenCorrectedName_WhenAccepted_ThenNameStoredAndAudited()
    {
        var o = await R2.OrgAsync(fx, "ux1-setup-name");
        var admin = await fx.AdminAsync(o);
        var (user, token) = await InviteAsync(o, admin, "Sam Setup");
        var anon = new ApiClient(fx.Api);

        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await anon.PostAsync($"/api/v1/auth/invitations/{token}", new { password = fx.Password, fullName = "   " }));
        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await anon.PostAsync($"/api/v1/auth/invitations/{token}", new { password = fx.Password, fullName = "Bad\u0007Name" }));
        Assert.Equal("Sam Setup", await NameAsync(o, user));

        await R2.OkJsonAsync(await anon.PostAsync($"/api/v1/auth/invitations/{token}", new { password = fx.Password, fullName = "  Samantha Setup " }));
        Assert.Equal("Samantha Setup", await NameAsync(o, user));
        var audit = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT old_value->>'full_name', new_value->>'full_name' FROM audit.audit_event WHERE entity_id = @u AND field_name = 'full_name'", ("u", user)));
        Assert.Equal("Sam Setup|Samantha Setup", Assert.Single(audit));
    }

    [Fact]
    public async Task AcceptInvitation_GivenNoName_WhenAccepted_ThenInvitedNameKept()
    {
        var o = await R2.OrgAsync(fx, "ux1-setup-noname");
        var admin = await fx.AdminAsync(o);
        var (user, token) = await InviteAsync(o, admin, "Nia Noname");
        await R2.OkJsonAsync(await new ApiClient(fx.Api).PostAsync($"/api/v1/auth/invitations/{token}", new { password = fx.Password }));
        Assert.Equal("Nia Noname", await NameAsync(o, user));
    }
}
