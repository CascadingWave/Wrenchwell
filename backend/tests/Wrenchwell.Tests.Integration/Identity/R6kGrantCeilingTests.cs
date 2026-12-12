using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// Gate 5 in-flight fix (R6k, decision D91): one shared grant ceiling (GrantCeiling) for every path that widens a person's
/// access. F1 team role grants and membership of teams that carry roles; F2 role editing (permissions added must be held
/// on all sites); F3 a named-site user grant also needs users.administer on those sites; F7 an invitation with an unknown
/// or retired role is a 422 field error. Red on 4a90368 (dev_scratch\r6k\logs\red_*.log), green after the fix.
/// </summary>
public sealed class R6kGrantCeilingTests(TestDatabase fx)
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

    private static object Invite(string email, Guid roleId, bool allSites, Guid[]? siteIds) => new
    {
        fullName = "Mal Mailbox", email, employeeNumber = (string?)null, roleId, allSites, siteIds, reason = "R6k ceiling", primarySiteId = (Guid?)null,
    };

    private static async Task<Guid> PlainUserAsync(ApiClient admin, ApprovalOrg o) =>
        Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users",
            Invite($"plain.{Suffix()}@{o.Org.Code}.test", Guid.Empty, true, null))))["userId"]!);

    private static async Task<Guid> TeamAsync(ApiClient c, ApprovalOrg o) =>
        Guid.Parse((string)(await R3.CreatedJsonAsync(await c.PostAsync("/api/v1/teams",
            new { name = "R6k crew " + Suffix(), description = (string?)null, siteId = o.Org.SiteId })))["id"]!);

    private static Task<HttpResponseMessage> TeamGrantAsync(ApiClient c, Guid team, Guid roleId, bool allSites, Guid[]? siteIds) =>
        c.PostAsync($"/api/v1/teams/{team}/roles", new { roleId, allSites, siteIds, reason = "R6k team grant" });

    private Task<long> TeamGrantsAsync(ApprovalOrg o, Guid team) =>
        fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.team_role_assignment WHERE team_id = @t", ("t", team));

    private Task<long> TeamMembersAsync(ApprovalOrg o, Guid team, Guid user) =>
        fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.team_member WHERE team_id = @t AND user_id = @u", ("t", team), ("u", user));

    /// <summary>
    /// A site user administrator who also runs teams: users.administer, users.create, users.view and teams.view/create/edit,
    /// on the organization's first site only.
    /// </summary>
    private async Task<(ApprovalOrg O, ApiClient Admin, Guid ActorId, ApiClient Actor)> SiteTeamAdministratorAsync()
    {
        var o = await R2.OrgAsync(fx, "r6k-team");
        var admin = await fx.AdminAsync(o);
        var role = await RoleAsync(admin, "Site team admins " + Suffix(),
            "users.administer", "users.create", "users.view", "teams.view", "teams.create", "teams.edit");
        var (id, client) = await PersonWithRoleAsync(o, role, "Tia Teamadmin", [o.Org.SiteId]);
        return (o, admin, id, client);
    }

    // ---------------------------------------------------------------- F1: team role grants and team membership

    [Fact] // PLT-18 AC4, PLT-16 AC4 (R6k F1): a site-limited user administrator cannot grant Administrator on all sites to a team; nothing is written
    public async Task R6k_F1_PLT18_AC4_GivenSiteLimitedAdministrator_WhenGrantingAdministratorAllSitesToTeam_ThenForbiddenAndNothingWritten()
    {
        var (o, _, _, actor) = await SiteTeamAdministratorAsync();
        var administrator = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Administrator);
        var team = await TeamAsync(actor, o);

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await TeamGrantAsync(actor, team, administrator, true, null));
        // also refused on the actor's own site: Administrator holds permissions the actor holds nowhere
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await TeamGrantAsync(actor, team, administrator, false, [o.Org.SiteId]));
        Assert.Equal(0L, await TeamGrantsAsync(o, team));
        Assert.Equal(0L, await R6.AuditCountAsync(fx, o.Org.OrgId, "team.role_granted", team));
    }

    [Fact] // PLT-18 AC4 (R6k F1): a team grant of a role holding one permission the actor lacks on the named site is refused; nothing is written
    public async Task R6k_F1_PLT18_AC4_GivenRoleWithPermissionActorLacks_WhenGrantingToTeamOnOwnSite_ThenForbidden()
    {
        var (o, admin, _, actor) = await SiteTeamAdministratorAsync();
        var wider = await RoleAsync(admin, "Viewers plus assets " + Suffix(), "users.view", "assets.view");
        var narrow = await RoleAsync(admin, "User viewers " + Suffix(), "users.view");
        var team = await TeamAsync(actor, o);

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await TeamGrantAsync(actor, team, wider, false, [o.Org.SiteId]));
        // users.view is held on one site only: an all-sites team grant of it is beyond the actor's ceiling
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await TeamGrantAsync(actor, team, narrow, true, null));
        Assert.Equal(0L, await TeamGrantsAsync(o, team));
        Assert.Equal(0L, await R6.AuditCountAsync(fx, o.Org.OrgId, "team.role_granted", team));
    }

    [Fact] // PLT-18 AC4 (R6k F1) control: a team grant on the actor's own site of a role whose permissions the actor holds there succeeds
    public async Task R6k_F1_PLT18_AC4_GivenRoleActorHoldsOnSite_WhenGrantingToTeamOnThatSite_ThenSucceeds()
    {
        var (o, admin, _, actor) = await SiteTeamAdministratorAsync();
        var narrow = await RoleAsync(admin, "User viewers " + Suffix(), "users.view");
        var team = await TeamAsync(actor, o);

        await R2.OkJsonAsync(await TeamGrantAsync(actor, team, narrow, false, [o.Org.SiteId]));
        Assert.Equal(1L, await TeamGrantsAsync(o, team));
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, "team.role_granted", team));
    }

    [Fact] // PLT-18 AC4, PLT-16 AC4 (R6k F1): a site-limited user administrator cannot add another person (a mailbox they control) to a team that carries Administrator; no membership is written
    public async Task R6k_F1_PLT18_AC4_GivenTeamCarryingAdministrator_WhenSiteLimitedAdministratorAddsMember_ThenForbiddenAndNoMember()
    {
        var (o, admin, _, actor) = await SiteTeamAdministratorAsync();
        var administrator = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Administrator);
        var narrow = await RoleAsync(admin, "User viewers " + Suffix(), "users.view");
        var mailbox = await PlainUserAsync(admin, o);

        // the organization administrator built a team that carries Administrator on all sites
        var team = await TeamAsync(admin, o);
        await R2.OkJsonAsync(await TeamGrantAsync(admin, team, administrator, true, null));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await actor.PostAsync($"/api/v1/teams/{team}/members", new { userId = mailbox }));
        Assert.Equal(0L, await TeamMembersAsync(o, team, mailbox));
        Assert.Equal(0L, await R6.AuditCountAsync(fx, o.Org.OrgId, "team.member_added", team));

        // every grant the team carries is checked at its own scope: one grant within the ceiling does not carry another
        var mixed = await TeamAsync(admin, o);
        await R2.OkJsonAsync(await TeamGrantAsync(admin, mixed, narrow, false, [o.Org.SiteId]));
        await R2.OkJsonAsync(await TeamGrantAsync(admin, mixed, narrow, true, null));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await actor.PostAsync($"/api/v1/teams/{mixed}/members", new { userId = mailbox }));
        Assert.Equal(0L, await TeamMembersAsync(o, mixed, mailbox));

        // control: a team carrying only a role the actor holds on its site accepts the member
        var small = await TeamAsync(admin, o);
        await R2.OkJsonAsync(await TeamGrantAsync(admin, small, narrow, false, [o.Org.SiteId]));
        await R2.OkJsonAsync(await actor.PostAsync($"/api/v1/teams/{small}/members", new { userId = mailbox }));
        Assert.Equal(1L, await TeamMembersAsync(o, small, mailbox));
    }

    [Fact] // PLT-18 AC4 (R6k F1) control: an organization-wide Administrator grants Administrator on all sites to a team and adds members to it
    public async Task R6k_F1_PLT18_AC4_GivenOrganizationAdministrator_WhenGrantingTeamRolesAndAddingMembers_ThenSucceeds()
    {
        var o = await R2.OrgAsync(fx, "r6k-team");
        var admin = await fx.AdminAsync(o);
        var administrator = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Administrator);
        var technician = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Technician);
        var mailbox = await PlainUserAsync(admin, o);
        var team = await TeamAsync(admin, o);

        await R2.OkJsonAsync(await TeamGrantAsync(admin, team, administrator, true, null));
        await R2.OkJsonAsync(await TeamGrantAsync(admin, team, technician, false, [o.Org.SiteId]));
        Assert.Equal(2L, await TeamGrantsAsync(o, team));
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/teams/{team}/members", new { userId = mailbox }));
        Assert.Equal(1L, await TeamMembersAsync(o, team, mailbox));
    }

    // ---------------------------------------------------------------- F2: role editing

    /// <summary>
    /// A role editor: roles.view, roles.create, roles.edit and assets.view on all sites, plus users.administer on the
    /// organization's first site only (a second assignment made by the organization administrator).
    /// </summary>
    private async Task<(ApprovalOrg O, ApiClient Admin, ApiClient Actor)> SiteLimitedRoleEditorAsync()
    {
        var o = await R2.OrgAsync(fx, "r6k-roles");
        var admin = await fx.AdminAsync(o);
        var editors = await RoleAsync(admin, "Role editors " + Suffix(), "roles.view", "roles.create", "roles.edit", "assets.view");
        var siteAdmins = await RoleAsync(admin, "Site user admins " + Suffix(), "users.administer");
        var (id, client) = await PersonWithRoleAsync(o, editors, "Rex Roleeditor");
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{id}/role-assignments",
            new { roleId = siteAdmins, allSites = false, siteIds = new[] { o.Org.SiteId }, reason = "R6k site admin" }));
        return (o, admin, client);
    }

    private static async Task<(int RowVersion, List<string> Permissions)> RoleStateAsync(ApiClient c, Guid id)
    {
        var r = await R2.OkJsonAsync(await c.GetAsync($"/api/v1/roles/{id}"));
        return ((int)r["rowVersion"]!, r["permissions"]!.AsArray().Select(p => (string)p!).OrderBy(p => p, StringComparer.Ordinal).ToList());
    }

    private static Task<HttpResponseMessage> PutRoleAsync(ApiClient c, Guid id, string name, int rowVersion, params string[] permissions) =>
        c.PutAsync($"/api/v1/roles/{id}", new { name, description = (string?)null, sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion });

    [Fact] // PLT-16 AC4 (R6k F2): a roles.edit holder with users.administer on one site only cannot add users.administer (or a key they lack) to a role; the role is unchanged
    public async Task R6k_F2_PLT16_AC4_GivenSiteLimitedRoleEditor_WhenAddingPermissionNotHeldOnAllSites_ThenForbiddenAndRoleUnchanged()
    {
        var (_, admin, actor) = await SiteLimitedRoleEditorAsync();
        var name = "Low role " + Suffix();
        var role = await RoleAsync(admin, name, "users.view");
        var before = await RoleStateAsync(admin, role);

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await PutRoleAsync(actor, role, name, before.RowVersion, "users.view", "users.administer"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await PutRoleAsync(actor, role, name, before.RowVersion, "users.view", "assets.edit"));
        var after = await RoleStateAsync(admin, role);
        Assert.Equal(before.RowVersion, after.RowVersion);
        Assert.Equal(before.Permissions, after.Permissions);
    }

    [Fact] // PLT-16 AC4 (R6k F2): creating a new role with a permission the actor does not hold on all sites is refused; no role is created
    public async Task R6k_F2_PLT16_AC4_GivenSiteLimitedRoleEditor_WhenCreatingRoleWithPermissionNotHeldOnAllSites_ThenForbiddenAndNoRole()
    {
        var (o, _, actor) = await SiteLimitedRoleEditorAsync();
        var name = "Sneaky admins " + Suffix();
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await actor.PostAsync("/api/v1/roles",
            new { name, description = (string?)null, sessionTimeoutOverrideMinutes = (int?)null, permissions = new[] { "users.administer" }, rowVersion = (int?)null }));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.role WHERE name = @n", ("n", name)));

        // control: a new role made of keys the actor holds on all sites is created
        await RoleAsync(actor, "Asset viewers " + Suffix(), "assets.view");
    }

    [Fact] // PLT-16 AC4 (R6k F2) controls: adding a key held on all sites succeeds; narrowing succeeds
    public async Task R6k_F2_PLT16_AC4_GivenSiteLimitedRoleEditor_WhenAddingKeyHeldOnAllSitesOrNarrowing_ThenSucceeds()
    {
        var (_, admin, actor) = await SiteLimitedRoleEditorAsync();
        var name = "Low role " + Suffix();
        var role = await RoleAsync(admin, name, "users.view", "users.administer");

        var s1 = await RoleStateAsync(admin, role);
        await R2.OkJsonAsync(await PutRoleAsync(actor, role, name, s1.RowVersion, "users.view", "users.administer", "assets.view"));
        var s2 = await RoleStateAsync(admin, role);
        Assert.Contains("assets.view", s2.Permissions);

        // narrowing: removing users.administer (which the actor holds on one site only) is allowed
        await R2.OkJsonAsync(await PutRoleAsync(actor, role, name, s2.RowVersion, "users.view", "assets.view"));
        Assert.Equal(["assets.view", "users.view"], (await RoleStateAsync(admin, role)).Permissions);
    }

    [Fact] // PLT-16 AC4 (R6k F2) control: an organization-wide Administrator widens a role they do not hold
    public async Task R6k_F2_PLT16_AC4_GivenOrganizationAdministrator_WhenWideningRole_ThenSucceeds()
    {
        var o = await R2.OrgAsync(fx, "r6k-roles");
        var admin = await fx.AdminAsync(o);
        var name = "Low role " + Suffix();
        var role = await RoleAsync(admin, name, "users.view");
        var s = await RoleStateAsync(admin, role);
        await R2.OkJsonAsync(await PutRoleAsync(admin, role, name, s.RowVersion, "users.view", "users.administer", "assets.edit"));
        Assert.Equal(["assets.edit", "users.administer", "users.view"], (await RoleStateAsync(admin, role)).Permissions);
    }

    // ---------------------------------------------------------------- F3: named-site user grants need users.administer there

    [Fact] // PLT-15 AC1, PLT-16 AC4 (R6k F3): holding the role's keys on site 1 but users.administer only on site 2, a grant on site 1 is refused (assign and invite)
    public async Task R6k_F3_PLT15_AC1_GivenUsersAdministerOnOtherSiteOnly_WhenGrantingOnSiteOne_ThenForbidden()
    {
        var o = await R2.OrgAsync(fx, "r6k-f3");
        var admin = await fx.AdminAsync(o);
        var site2 = await fx.CreateSiteAsync(o.Org.OrgId, "Ceiling Depot", "CK2");
        var viewers = await RoleAsync(admin, "User viewers " + Suffix(), "users.view", "users.create");
        var siteAdmins = await RoleAsync(admin, "Site user admins " + Suffix(), "users.administer");
        var granted = await RoleAsync(admin, "Just viewers " + Suffix(), "users.view");
        var (actorId, actor) = await PersonWithRoleAsync(o, viewers, "Fay Fieldadmin", [o.Org.SiteId]);
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{actorId}/role-assignments",
            new { roleId = siteAdmins, allSites = false, siteIds = new[] { site2 }, reason = "R6k other site" }));
        var colleague = await PlainUserAsync(admin, o);

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await actor.PostAsync($"/api/v1/users/{colleague}/role-assignments",
            new { roleId = granted, allSites = false, siteIds = new[] { o.Org.SiteId }, reason = "R6k F3" }));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.role_assignment WHERE user_id = @u", ("u", colleague)));

        var email = $"fen.{Suffix()}@{o.Org.Code}.test";
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await actor.PostAsync("/api/v1/users", Invite(email, granted, false, [o.Org.SiteId])));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.app_user WHERE lower(email) = @e", ("e", email)));
    }

    // ---------------------------------------------------------------- F7: invitation with an unknown or retired role

    [Fact] // PLT-15 AC1 (R6k F7): an invitation naming a never-existing or a retired role is a 422 field error on roleId, not 403 (the role is checked before the ceiling); nothing is created
    public async Task R6k_F7_PLT15_AC1_GivenUnknownOrRetiredRole_WhenInviting_Then422OnRoleIdAndNothingCreated()
    {
        var o = await R2.OrgAsync(fx, "r6k-invite");
        var admin = await fx.AdminAsync(o);
        var retired = await RoleAsync(admin, "Old crew " + Suffix(), "users.view");
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.PostAsync($"/api/v1/roles/{retired}/retire", new { reason = "R6k retired" }));
        // a site user administrator: an all-sites invitation would be beyond the ceiling, yet the unknown role answers first
        var siteAdmins = await RoleAsync(admin, "Site user admins " + Suffix(), "users.administer", "users.create", "users.view");
        var (_, actor) = await PersonWithRoleAsync(o, siteAdmins, "Ivy Inviter", [o.Org.SiteId]);

        foreach (var (client, roleId, allSites) in new[] { (actor, Guid.NewGuid(), true), (actor, retired, true), (actor, retired, false), (admin, Guid.NewGuid(), true), (admin, retired, true) })
        {
            var email = $"ghost.{Suffix()}@{o.Org.Code}.test";
            var problem = await R4Assets.ProblemAsync(await client.PostAsync("/api/v1/users", Invite(email, roleId, allSites, allSites ? null : [o.Org.SiteId])), (HttpStatusCode)422);
            Assert.NotNull(problem["errors"]!["roleId"]);
            Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.app_user WHERE lower(email) = @e", ("e", email)));
            Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.invitation WHERE lower(email) = @e", ("e", email)));
        }
    }
}
