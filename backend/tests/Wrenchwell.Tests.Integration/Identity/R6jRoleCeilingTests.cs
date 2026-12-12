using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// Review fix round 2 (R6j, decision D90), item C1: a role grant has a ceiling. A person may invite with, or assign, only
/// a role whose every permission they hold themselves on the requested sites (an all-sites grant: each permission on all
/// sites, plus users.administer on all sites). Red on 04b2a0f (dev_scratch\r6j\logs\red_c1.log), green after the fix.
/// </summary>
public sealed class R6jRoleCeilingTests(TestDatabase fx)
{
    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];

    private static async Task<Guid> RoleAsync(ApiClient admin, string name, params string[] permissions) =>
        Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/roles",
            new { name, description = (string?)null, sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null })))["id"]!);

    private async Task<(Guid Id, ApiClient Client)> PersonWithRoleAsync(ApprovalOrg o, Guid roleId, string name, IReadOnlyList<Guid>? sites = null)
    {
        var email = $"{name.ToLowerInvariant().Replace(' ', '.')}.{Suffix()}@{o.Org.Code}.test";
        var id = await fx.CreateUserWithRoleAsync(o.Org.OrgId, name, email, roleId, sites);
        return (id, await fx.SessionAsync(o.Org.Code, email));
    }

    /// <summary>A site administrator: users.administer, users.create and users.view on the organization's first site only.</summary>
    private async Task<(ApprovalOrg O, ApiClient Admin, Guid ActorId, ApiClient Actor)> SiteAdministratorAsync()
    {
        var o = await R2.OrgAsync(fx, "r6j-ceiling");
        var admin = await fx.AdminAsync(o);
        var role = await RoleAsync(admin, "Site user admins " + Suffix(), "users.administer", "users.create", "users.view");
        var (id, client) = await PersonWithRoleAsync(o, role, "Sid Siteadmin", [o.Org.SiteId]);
        return (o, admin, id, client);
    }

    private static object Invite(string email, Guid roleId, bool allSites, Guid[]? siteIds) => new
    {
        fullName = "Mal Mailbox", email, employeeNumber = (string?)null, roleId, allSites, siteIds, reason = "R6j ceiling", primarySiteId = (Guid?)null,
    };

    private static Task<HttpResponseMessage> AssignAsync(ApiClient c, Guid userId, Guid roleId, bool allSites, Guid[]? siteIds) =>
        c.PostAsync($"/api/v1/users/{userId}/role-assignments", new { roleId, allSites, siteIds, reason = "R6j ceiling" });

    /// <summary>A person holding no role, invited by the organization administrator.</summary>
    private static async Task<Guid> PlainUserAsync(ApiClient admin, ApprovalOrg o) =>
        Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users",
            Invite($"plain.{Suffix()}@{o.Org.Code}.test", Guid.Empty, true, null))))["userId"]!);

    private Task<long> GrantsAsync(ApprovalOrg o, Guid userId) =>
        fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.role_assignment WHERE user_id = @u AND effective_to IS NULL", ("u", userId));

    [Fact] // PLT-16 AC4 (R6j C1): a site-limited user administrator cannot invite a mailbox they control with the organization-wide Administrator role; nothing is written
    public async Task R6j_C1_GivenSiteLimitedUserAdministrator_WhenInvitingWithAdministratorOnAllSites_ThenForbiddenAndNoUserInvitationOrGrant()
    {
        var (o, _, actorId, actor) = await SiteAdministratorAsync();
        var administrator = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Administrator);
        var grantsBefore = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.role_assignment WHERE granted_by = @a", ("a", actorId));
        var email = $"mal.{Suffix()}@{o.Org.Code}.test";

        var res = await actor.PostAsync("/api/v1/users", Invite(email, administrator, true, null));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, res);
        Assert.False(LinkTokens.HasInvitationLink(await res.Content.ReadAsStringAsync()));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.app_user WHERE lower(email) = @e", ("e", email)));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.invitation WHERE lower(email) = @e", ("e", email)));
        Assert.Equal(grantsBefore, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.role_assignment WHERE granted_by = @a", ("a", actorId)));

        // also refused on the actor's own site: the Administrator role holds permissions the actor does not hold anywhere
        var email2 = $"mal2.{Suffix()}@{o.Org.Code}.test";
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await actor.PostAsync("/api/v1/users", Invite(email2, administrator, false, [o.Org.SiteId])));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.app_user WHERE lower(email) = @e", ("e", email2)));
    }

    [Fact] // PLT-16 AC4 (R6j C1): the same actor cannot assign Administrator to an existing colleague (all sites or their own site)
    public async Task R6j_C1_GivenSiteLimitedUserAdministrator_WhenAssigningAdministrator_ThenForbiddenAndNoGrant()
    {
        var (o, admin, _, actor) = await SiteAdministratorAsync();
        var administrator = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Administrator);
        var colleague = await PlainUserAsync(admin, o);

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await AssignAsync(actor, colleague, administrator, true, null));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await AssignAsync(actor, colleague, administrator, false, [o.Org.SiteId]));
        Assert.Equal(0L, await GrantsAsync(o, colleague));
    }

    [Fact] // PLT-16 AC4 (R6j C1): a role containing one permission the actor does not hold is refused, even on the actor's own site; an all-sites grant of a role the actor holds only on one site is refused
    public async Task R6j_C1_GivenRoleWithPermissionActorLacks_WhenAssigning_ThenForbidden()
    {
        var (o, admin, _, actor) = await SiteAdministratorAsync();
        var wider = await RoleAsync(admin, "Viewers plus assets " + Suffix(), "users.view", "assets.view");
        var narrow = await RoleAsync(admin, "User viewers " + Suffix(), "users.view");
        var colleague = await PlainUserAsync(admin, o);

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await AssignAsync(actor, colleague, wider, false, [o.Org.SiteId]));
        // users.view is held on one site only: an all-sites grant of it is beyond the actor's ceiling
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await AssignAsync(actor, colleague, narrow, true, null));
        Assert.Equal(0L, await GrantsAsync(o, colleague));
    }

    [Fact] // PLT-16 AC4 (R6j C1) control: a named-site grant inside the actor's own sites of a role whose permissions the actor holds there succeeds (assign and invite)
    public async Task R6j_C1_GivenRoleActorHoldsOnSite_WhenAssigningOnThatSite_ThenSucceeds()
    {
        var (o, admin, _, actor) = await SiteAdministratorAsync();
        var narrow = await RoleAsync(admin, "User viewers " + Suffix(), "users.view");
        var colleague = await PlainUserAsync(admin, o);

        await R2.OkJsonAsync(await AssignAsync(actor, colleague, narrow, false, [o.Org.SiteId]));
        Assert.Equal(1L, await GrantsAsync(o, colleague));

        var email = $"vic.{Suffix()}@{o.Org.Code}.test";
        var invited = await R3.CreatedJsonAsync(await actor.PostAsync("/api/v1/users", Invite(email, narrow, false, [o.Org.SiteId])));
        Assert.Equal(1L, await GrantsAsync(o, Guid.Parse((string)invited["userId"]!)));
    }

    [Fact] // PLT-16 AC4 (R6j C1) control: an organization-wide Administrator (every permission on all sites) grants any role, Administrator on all sites included
    public async Task R6j_C1_GivenOrganizationAdministrator_WhenGrantingAdministratorOnAllSites_ThenSucceeds()
    {
        var o = await R2.OrgAsync(fx, "r6j-ceiling");
        var admin = await fx.AdminAsync(o);
        var administrator = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Administrator);
        var technician = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Technician);
        var colleague = await PlainUserAsync(admin, o);

        await R2.OkJsonAsync(await AssignAsync(admin, colleague, administrator, true, null));
        await R2.OkJsonAsync(await AssignAsync(admin, colleague, technician, false, [o.Org.SiteId]));
        Assert.Equal(2L, await GrantsAsync(o, colleague));
        var invited = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users", Invite($"ada2.{Suffix()}@{o.Org.Code}.test", administrator, true, null)));
        Assert.Equal(1L, await GrantsAsync(o, Guid.Parse((string)invited["userId"]!)));
    }
}
