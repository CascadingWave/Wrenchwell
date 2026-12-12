using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// Gate 4 Compliance/Security fix loop, round R6f (decision D84), findings 1 to 4: privilege escalation paths through
/// invitations, service accounts, team membership and delegation. Each test reproduced its finding on the code before the
/// fix (red logs in dev_scratch\r6f\logs) and holds the fixed behavior, with a control showing the legitimate path.
/// </summary>
public sealed class R6fAccessFixTests(TestDatabase fx)
{
    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];

    private static DateOnly InDays(int d) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(d);

    private static async Task<Guid> RoleAsync(ApiClient admin, string name, params string[] permissions) =>
        Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/roles",
            new { name, description = (string?)null, sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null })))["id"]!);

    /// <summary>A signed-in person holding exactly one custom role (all sites, or the sites given).</summary>
    private async Task<(Guid Id, ApiClient Client)> PersonWithRoleAsync(ApprovalOrg o, Guid roleId, string name, IReadOnlyList<Guid>? sites = null)
    {
        var email = $"{name.ToLowerInvariant().Replace(' ', '.')}.{Suffix()}@{o.Org.Code}.test";
        var id = await fx.CreateUserWithRoleAsync(o.Org.OrgId, name, email, roleId, sites);
        return (id, await fx.SessionAsync(o.Org.Code, email));
    }

    private Task<long> DeniedAsync(Guid org, Guid actorId) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied' AND actor_id = @a", ("a", actorId));

    private static object Invite(string email, Guid roleId) => new
    {
        fullName = "Eve Invitee", email, employeeNumber = (string?)null, roleId, allSites = true, siteIds = (Guid[]?)null, reason = "QA invite", primarySiteId = (Guid?)null,
    };

    // ---------------------------------------------------------------- finding 1

    [Fact] // R6f finding 1 (High): users.create alone cannot attach a role at invite (it needs users.administer, like assigning one); inviting without a role works
    public async Task R6f_F1_GivenUsersCreateOnly_WhenInvitingWithAdministratorRole_ThenRefusedAuditedAndNothingWritten()
    {
        var o = await R2.OrgAsync(fx, "r6f-invite");
        var admin = await fx.AdminAsync(o);
        var inviterRole = await RoleAsync(admin, "Inviters " + Suffix(), "users.create", "users.view");
        var (inviterId, inviter) = await PersonWithRoleAsync(o, inviterRole, "Ivy Inviter");
        var administrator = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Administrator);

        var email = $"eve.{Suffix()}@{o.Org.Code}.test";
        var denied = await DeniedAsync(o.Org.OrgId, inviterId);
        var res = await inviter.PostAsync("/api/v1/users", Invite(email, administrator));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, res);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.app_user WHERE lower(email) = @e", ("e", email)));
        Assert.Equal(denied + 1, await DeniedAsync(o.Org.OrgId, inviterId));

        // inviting without a role (no role id) is what users.create allows: the person is invited holding nothing
        var plain = $"pat.{Suffix()}@{o.Org.Code}.test";
        var created = await R3.CreatedJsonAsync(await inviter.PostAsync("/api/v1/users", Invite(plain, Guid.Empty)));
        var userId = Guid.Parse((string)created["userId"]!);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.role_assignment WHERE user_id = @u", ("u", userId)));

        // control: an administrator (users.administer) attaches the role at invite
        var withRole = $"ron.{Suffix()}@{o.Org.Code}.test";
        var byAdmin = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users", Invite(withRole, administrator)));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.role_assignment WHERE user_id = @u AND effective_to IS NULL",
            ("u", Guid.Parse((string)byAdmin["userId"]!))));
    }

    [Fact] // R6f finding 1 (High): a non-person actor (service account) never invites, so it never receives a one-time accept link
    public async Task R6f_F1_GivenServiceAccountActor_WhenInviting_ThenForbiddenAndNoLinkOrUser()
    {
        var o = await R2.OrgAsync(fx, "r6f-invite");
        var email = $"mo.{Suffix()}@{o.Org.Code}.test";
        var administrator = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Administrator);
        var outcome = await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            sp.GetRequiredService<ActorContext>().SetServiceAccount(o.Org.OrgId, Ids.New(), "QA machine", Ids.New(), ["users.create", "users.administer"]);
            try
            {
                var r = await sp.GetRequiredService<UserService>().InviteAsync(new InviteUserRequest("Mo Machine", email, null, administrator, true, null, "QA", null));
                return "returned link " + (r.AcceptPath is null ? "none" : "present");
            }
            catch (ForbiddenException)
            {
                return "forbidden";
            }
            catch (Exception e)
            {
                return "failed: " + e.GetType().Name;
            }
        });
        Assert.Equal("forbidden", outcome);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.app_user WHERE lower(email) = @e", ("e", email)));
    }

    // ---------------------------------------------------------------- finding 2

    [Theory] // R6f finding 2 (High): identity and administration areas are never machine scopes
    [InlineData("users.create")]
    [InlineData("roles.edit")]
    [InlineData("teams.edit")]
    [InlineData("service_accounts.create")]
    [InlineData("delegations.view")]
    [InlineData("configuration.edit")]
    [InlineData("organization.edit")]
    public async Task R6f_F2_GivenIdentityAdminScope_WhenServiceAccountSaved_ThenRefusedAndNotOffered(string scope)
    {
        var o = await R2.OrgAsync(fx, "r6f-sa");
        var admin = await fx.AdminAsync(o);
        var res = await admin.PostAsync("/api/v1/service-accounts", new { name = "Escalator " + Suffix(), purpose = "QA", ownerUserId = o.Org.AdminId, scopes = new[] { scope } });
        await R2.AssertStatusAsync((HttpStatusCode)422, res);
        var detailScopes = await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<ServiceAccountService>().AvailableScopesAsync());
        Assert.DoesNotContain(scope, detailScopes);
        Assert.Contains("assets.view", detailScopes); // control: ordinary data scopes stay available
    }

    [Fact] // R6f finding 2 (High): an account's scopes and a key's scopes are bounded by the creating person's own grants on all sites (keys act on every site)
    public async Task R6f_F2_GivenSiteScopedCreator_WhenCreatingAccountOrKeyBeyondOwnAllSiteGrants_ThenRefused()
    {
        var o = await R2.OrgAsync(fx, "r6f-sa");
        var admin = await fx.AdminAsync(o);
        var role = await RoleAsync(admin, "Integration owners " + Suffix(), "service_accounts.view", "service_accounts.create", "service_accounts.edit", "service_accounts.administer", "assets.view");
        var (creatorId, creator) = await PersonWithRoleAsync(o, role, "Sal Sitebound", [o.Org.SiteId]);

        var denied = await DeniedAsync(o.Org.OrgId, creatorId);
        // a scope the creator does not hold at all, and one held only on one site: both refused
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await creator.PostAsync("/api/v1/service-accounts",
            new { name = "Meter feed " + Suffix(), purpose = "QA", ownerUserId = creatorId, scopes = new[] { "meters.create" } }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await creator.PostAsync("/api/v1/service-accounts",
            new { name = "Asset feed " + Suffix(), purpose = "QA", ownerUserId = creatorId, scopes = new[] { "assets.view" } }));
        Assert.Equal(denied + 2, await DeniedAsync(o.Org.OrgId, creatorId));

        // a key is a new grant on all sites: the site-bound creator cannot mint one even on an account an administrator made
        var account = await R6.ServiceAccountAsync(admin, o.Org.AdminId, "Asset reader " + Suffix(), "assets.view");
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await creator.PostAsync($"/api/v1/service-accounts/{account}/keys", new { label = "qa", scopes = new[] { "assets.view" }, expiresOn = InDays(30) }));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.api_key WHERE service_account_id = @a", ("a", account)));

        // control: an administrator holding assets.view on all sites mints the key
        var key = await R6.KeyAsync(admin, account, InDays(30), "assets.view");
        Assert.StartsWith("wwk_", (string)key["key"]!);
    }

    [Fact] // R6f finding 2 (High): an account stored with an identity scope before the fix gets nothing from it (the key validator drops non-machine areas)
    public async Task R6f_F2_GivenLegacyAccountWithUsersScope_WhenKeyCallsUsersRoute_ThenForbidden()
    {
        var o = await R2.OrgAsync(fx, "r6f-sa");
        var admin = await fx.AdminAsync(o);
        var account = await R6.ServiceAccountAsync(admin, o.Org.AdminId, "Legacy " + Suffix(), "assets.view");
        var key = await R6.KeyAsync(admin, account, InDays(30), "assets.view");
        var keyId = Guid.Parse((string)key["id"]!);
        await fx.AsAppAsync(o.Org.OrgId, c => Sql.ExecAsync(c,
            "UPDATE app.service_account SET permissions = '[\"assets.view\",\"users.view\"]'::jsonb, row_version = row_version + 1 WHERE id = @a", ("a", account)), commit: true);
        await fx.AsAppAsync(o.Org.OrgId, c => Sql.ExecAsync(c,
            "UPDATE app.api_key SET scopes = ARRAY['assets.view','users.view'], row_version = row_version + 1 WHERE id = @k", ("k", keyId)), commit: true);
        using var http = R6.Machine(fx, (string)key["key"]!);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/v1/users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/v1/assets?page=1&pageSize=5")).StatusCode); // control: the data scope works
    }

    [Fact] // R6f finding 2 (High): the D81 self-widen rule also binds non-person actors: a service account never widens any role
    public async Task R6f_F2_GivenServiceAccountActor_WhenAddingPermissionsToRole_ThenForbidden()
    {
        var o = await R2.OrgAsync(fx, "r6f-sa");
        var admin = await fx.AdminAsync(o);
        var roleId = await RoleAsync(admin, "Widen target " + Suffix(), "assets.view");
        var role = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/roles/{roleId}"));
        var rv = (int)role["rowVersion"]!;
        var outcome = await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            sp.GetRequiredService<ActorContext>().SetServiceAccount(o.Org.OrgId, Ids.New(), "QA machine", Ids.New(), ["roles.edit"]);
            try
            {
                await sp.GetRequiredService<RoleService>().SaveAsync(roleId, new SaveRoleRequest((string)role["name"]!, null, null, ["assets.view", "users.administer"], rv));
                return "widened";
            }
            catch (ForbiddenException)
            {
                return "forbidden";
            }
        });
        Assert.Equal("forbidden", outcome);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.role_permission WHERE role_id = @r AND effective_to IS NULL", ("r", roleId)));
    }

    // ---------------------------------------------------------------- finding 3

    [Fact] // R6f finding 3 (Medium): teams.edit cannot add oneself (or anyone) to a team that carries role grants; users.administer can add others, never oneself
    public async Task R6f_F3_GivenTeamWithRoleGrant_WhenTeamEditorAddsSelf_ThenRefusedAndNotMember()
    {
        var o = await R2.OrgAsync(fx, "r6f-team");
        var admin = await fx.AdminAsync(o);
        var admin2 = await fx.Admin2Async(o);
        var team = Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/teams", new { name = "Escalation crew " + Suffix(), description = (string?)null, siteId = o.Org.SiteId, rowVersion = (int?)null })))["id"]!);
        var administrator = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Administrator);
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/teams/{team}/roles", new { roleId = administrator, allSites = true, siteIds = (Guid[]?)null, reason = "QA team grant" }));
        var editorRole = await RoleAsync(admin, "Team editors " + Suffix(), "teams.view", "teams.edit");
        var (editorId, editor) = await PersonWithRoleAsync(o, editorRole, "Ted Teamedit");

        var denied = await DeniedAsync(o.Org.OrgId, editorId);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await editor.PostAsync($"/api/v1/teams/{team}/members", new { userId = editorId }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await editor.PostAsync($"/api/v1/teams/{team}/members", new { userId = o.Org.TechId }));
        Assert.Equal(denied + 2, await DeniedAsync(o.Org.OrgId, editorId));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.team_member WHERE team_id = @t", ("t", team)));

        // an administrator cannot add themselves either (same rule as their own role assignments) ...
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin2.PostAsync($"/api/v1/teams/{team}/members", new { userId = o.Admin2Id }));
        // ... but may add someone else
        await R2.OkJsonAsync(await admin2.PostAsync($"/api/v1/teams/{team}/members", new { userId = o.Org.TechId }));

        // control: a team with no role grants stays open to teams.edit, including adding oneself
        var plain = Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/teams", new { name = "Plain crew " + Suffix(), description = (string?)null, siteId = o.Org.SiteId, rowVersion = (int?)null })))["id"]!);
        await R2.OkJsonAsync(await editor.PostAsync($"/api/v1/teams/{plain}/members", new { userId = editorId }));
    }

    // ---------------------------------------------------------------- finding 4

    [Fact] // R6f finding 4 (Medium): a delegation.administer holder cannot make themselves the delegate of another approver
    public async Task R6f_F4_GivenDelegationForOtherApprover_WhenDelegateIsActor_ThenRefused()
    {
        var o = await R2.OrgAsync(fx, "r6f-deleg");
        var admin = await fx.AdminAsync(o);
        object Body(Guid delegateId) => new
        {
            delegatorId = o.Admin2Id, delegateId, startsOn = InDays(1), endsOn = InDays(5), areas = new[] { "transfers" }, allSites = true, siteIds = Array.Empty<Guid>(), reason = "QA leave",
        };
        var denied = await DeniedAsync(o.Org.OrgId, o.Org.AdminId);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.PostAsync("/api/v1/delegations", Body(o.Org.AdminId)));
        Assert.Equal(denied + 1, await DeniedAsync(o.Org.OrgId, o.Org.AdminId));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.delegation WHERE delegate_id = @d AND delegator_id = @a", ("d", o.Org.AdminId), ("a", o.Admin2Id)));

        // control: the same administrator names someone else as the delegate
        var ok = await admin.PostAsync("/api/v1/delegations", Body(o.Org.TechId));
        Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());
    }
}
