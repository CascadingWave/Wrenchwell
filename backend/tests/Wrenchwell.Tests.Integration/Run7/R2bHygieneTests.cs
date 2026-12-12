using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 round R2b, CO-R7-18 (hygiene triage), the integration rows. Everything is reached through HTTP or SQL text, so the file
/// compiles before the fixes exist and fails at run time (red). Row 8 (AC3) lives in Api/RecordsRouteSurfaceTests (the entry names
/// that file); row 2 (AC1 constants) is a unit test (Wrenchwell.Tests.Unit/Run7/R2bCustodyConstantTests); row 13 (AC4) is structural.
///
/// Assumptions encoded (QA; each lives here once):
/// H1. GET /custody accepts sort (holder | asset | dueBackAt | checkedOutAt) and dir (asc | desc) through the shared SortMap with an
///     id tiebreak; an unknown key answers 200 with the default overdue-first order (row 3).
/// H2. GrantCeiling.EnsureRoleWithinAsync refuses allSites=false with no site ids: 422 with errors.siteIds at the assignment
///     (POST /users/{id}/role-assignments) and invitation (POST /users) entry points, raised before the permission ceiling (so a role
///     the actor could not grant anyway answers 422 siteIds, not 403); on the team-join path (POST /teams/{id}/members) a carried
///     grant whose site scope names no site is refused 403 (Gate 3 decision; G1, row 18).
/// H3. Row 19 (G4) is a pin: the carried-grants query of the team join keeps omitting EffectiveFrom, so joining a team whose only
///     grant is future-dated and above the actor's ceiling is refused 403 (behaviour unchanged).
/// Test setup that the API cannot express (an empty site scope, a future-dated team grant) is one superuser statement with
/// triggers off (R2.SuperExecWithoutTriggersAsync), the existing pattern; it never asserts product behaviour by itself.
/// </summary>
public sealed class R2bHygieneTests(TestDatabase fx)
{
    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];

    // ================================================================================================ AC1 custody list sort (row 3)

    private static readonly SemaphoreSlim CustodyGate = new(1, 1);
    private static (CustodyQa.Ctx X, List<string> DueAsc)? _custody;

    /// <summary>Five tools of one fresh organization checked out by the administrator, due in 1..5 days (checked out in a shuffled order).</summary>
    private async Task<(CustodyQa.Ctx X, List<string> DueAsc)> FiveRecordsAsync()
    {
        await CustodyGate.WaitAsync();
        try
        {
            if (_custody is { } hit) return hit;
            var x = await CustodyQa.SetupAsync(fx, "r7-r2b-custody-sort", "Sort wrench 0");
            var assets = new List<Guid> { x.Asset };
            for (var i = 1; i < 5; i++) assets.Add(await CustodyQa.AssetInAsync(x.Admin, x.ToolClass, x.S.Room1, $"Sort wrench {i}"));
            var now = DateTimeOffset.UtcNow;
            var byDue = new List<(DateTimeOffset Due, string Id)>();
            foreach (var (asset, days) in assets.Zip(new[] { 3, 1, 5, 2, 4 }))
            {
                var due = now.AddDays(days);
                var rec = await CustodyQa.CheckOutOkAsync(x.Admin, CustodyQa.CheckOut(asset, due: due));
                byDue.Add((due, (string)rec["id"]!));
            }

            _custody = (x, byDue.OrderBy(d => d.Due).Select(d => d.Id).ToList());
            return _custody.Value;
        }
        finally
        {
            CustodyGate.Release();
        }
    }

    private static async Task<List<string>> IdsAsync(ApiClient c, string query)
    {
        var page = await CustodyQa.OkAsync(await c.GetAsync($"{CustodyQa.Base}?{query}"), $"GET /custody?{query}");
        return page["items"]!.AsArray().Select(i => (string)i!["id"]!).ToList();
    }

    [Fact] // CO-R7-18-AC1 (row 3): sort=dueBackAt&dir=asc lists by due date ascending and dir=desc is its exact reverse (RED today: the sort is ignored, both answer the overdue-first order)
    public async Task CO_R7_18_AC1_GivenFiveCustodyRecords_WhenSortedByDueBackAtAscThenDesc_ThenReverses()
    {
        var (x, dueAsc) = await FiveRecordsAsync();
        var asc = await IdsAsync(x.Admin, "sort=dueBackAt&dir=asc&pageSize=50");
        var desc = await IdsAsync(x.Admin, "sort=dueBackAt&dir=desc&pageSize=50");

        Assert.Equal(dueAsc, asc);
        Assert.Equal(Enumerable.Reverse(asc).ToList(), desc);
    }

    [Fact] // CO-R7-18-AC1: an unknown sort key answers 200 with the default overdue-first order (none overdue here: due ascending), never an error
    public async Task CO_R7_18_AC1_GivenUnknownSortKey_WhenListed_ThenDefaultOrderWith200()
    {
        var (x, dueAsc) = await FiveRecordsAsync();
        var res = await x.Admin.GetAsync($"{CustodyQa.Base}?sort=noSuchKey&dir=desc&pageSize=50");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(await IdsAsync(x.Admin, "pageSize=50"), await IdsAsync(x.Admin, "sort=noSuchKey&dir=desc&pageSize=50"));
        Assert.Equal(dueAsc, await IdsAsync(x.Admin, "pageSize=50"));
    }

    [Fact] // CO-R7-18-AC1: paging is stable under a sort (id tiebreak): pages of two continue each other without repeats and together equal the full list
    public async Task CO_R7_18_AC1_GivenSortedPages_WhenReadPageByPage_ThenContinuousWithoutRepeats()
    {
        var (x, _) = await FiveRecordsAsync();
        var full = await IdsAsync(x.Admin, "sort=dueBackAt&dir=desc&pageSize=50");
        var paged = new List<string>();
        for (var p = 1; p <= 3; p++) paged.AddRange(await IdsAsync(x.Admin, $"sort=dueBackAt&dir=desc&pageSize=2&page={p}"));

        Assert.Equal(full.Count, paged.Distinct().Count());
        Assert.Equal(full, paged);
    }

    // ================================================================================================ AC5 grant ceiling (rows 18, 19)

    private static async Task<Guid> RoleAsync(ApiClient admin, string name, params string[] permissions) =>
        Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/roles",
            new { name, description = (string?)null, sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null })))["id"]!);

    private static object Invite(string email, Guid roleId, bool allSites, Guid[]? siteIds) => new
    {
        fullName = "Nell Nosite", email, employeeNumber = (string?)null, roleId, allSites, siteIds, reason = "R7 R2b ceiling", primarySiteId = (Guid?)null,
    };

    private static async Task<Guid> PlainUserAsync(ApiClient admin, ApprovalOrg o) =>
        Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users",
            Invite($"plain.{Suffix()}@{o.Org.Code}.test", Guid.Empty, true, null))))["userId"]!);

    private static async Task<Guid> TeamAsync(ApiClient c, ApprovalOrg o) =>
        Guid.Parse((string)(await R3.CreatedJsonAsync(await c.PostAsync("/api/v1/teams",
            new { name = "R7 crew " + Suffix(), description = (string?)null, siteId = o.Org.SiteId })))["id"]!);

    private static Task<HttpResponseMessage> TeamGrantAsync(ApiClient c, Guid team, Guid roleId, bool allSites, Guid[]? siteIds) =>
        c.PostAsync($"/api/v1/teams/{team}/roles", new { roleId, allSites, siteIds, reason = "R7 R2b team grant" });

    private Task<long> TeamMembersAsync(ApprovalOrg o, Guid team, Guid user) =>
        fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.team_member WHERE team_id = @t AND user_id = @u", ("t", team), ("u", user));

    private sealed record Ceiling(ApprovalOrg O, ApiClient Admin, ApiClient Actor, Guid UserViewers, Guid WorkOrderViewers);

    /// <summary>
    /// A site-limited user administrator (users.administer, users.create, users.view, teams.view/create/edit on the first site
    /// only), a role they hold there (users.view) and a role holding a permission they hold nowhere (work_orders.view).
    /// </summary>
    private async Task<Ceiling> CeilingAsync()
    {
        var o = await R2.OrgAsync(fx, "r7-r2b-ceiling");
        var admin = await fx.AdminAsync(o);
        var actorRole = await RoleAsync(admin, "Site team admins " + Suffix(), "users.administer", "users.create", "users.view", "teams.view", "teams.create", "teams.edit");
        var email = $"gil.granter.{Suffix()}@{o.Org.Code}.test";
        await fx.CreateUserWithRoleAsync(o.Org.OrgId, "Gil Granter", email, actorRole, [o.Org.SiteId]);
        return new Ceiling(o, admin, await fx.SessionAsync(o.Org.Code, email),
            await RoleAsync(admin, "User viewers " + Suffix(), "users.view"), await RoleAsync(admin, "Order viewers " + Suffix(), "work_orders.view"));
    }

    [Fact] // CO-R7-18-AC5 (row 18, G1, RS): a site-limited administrator granting a role with allSites false and siteIds [] gets 422 siteIds at the ceiling, before the permission check (RED today: the empty list passes the ceiling vacuously and the role's uncovered permission answers 403); nothing is written
    public async Task CO_R7_18_AC5_GivenEmptyNamedSiteList_WhenAssigningRole_Then422SiteIds()
    {
        var x = await CeilingAsync();
        var colleague = await PlainUserAsync(x.Admin, x.O);

        foreach (var role in new[] { x.WorkOrderViewers, x.UserViewers })
        {
            var problem = await R4Assets.ProblemAsync(await x.Actor.PostAsync($"/api/v1/users/{colleague}/role-assignments",
                new { roleId = role, allSites = false, siteIds = Array.Empty<Guid>(), reason = "R7 R2b empty list" }), (HttpStatusCode)422);
            Assert.NotNull(problem["errors"]?["siteIds"]);
        }

        Assert.Equal(0L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.role_assignment WHERE user_id = @u", ("u", colleague)));
    }

    [Fact] // CO-R7-18-AC5 (row 18, G1): the invitation entry point refuses the same empty named-site grant 422 siteIds (RED today: 403 from the uncovered permission); no user and no invitation are created
    public async Task CO_R7_18_AC5_GivenEmptyNamedSiteList_WhenInvitingWithRole_Then422SiteIdsAndNothingCreated()
    {
        var x = await CeilingAsync();
        var email = $"nell.{Suffix()}@{x.O.Org.Code}.test";

        var problem = await R4Assets.ProblemAsync(await x.Actor.PostAsync("/api/v1/users", Invite(email, x.WorkOrderViewers, false, [])), (HttpStatusCode)422);

        Assert.NotNull(problem["errors"]?["siteIds"]);
        Assert.Equal(0L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.app_user WHERE lower(email) = @e", ("e", email)));
        Assert.Equal(0L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.invitation WHERE lower(email) = @e", ("e", email)));
    }

    [Fact] // CO-R7-18-AC5 sibling: a valid single-site grant of a role the actor holds on that site still succeeds (assignment and invitation)
    public async Task CO_R7_18_AC5_GivenSingleOwnSite_WhenGrantingHeldRole_ThenSucceeds()
    {
        var x = await CeilingAsync();
        var colleague = await PlainUserAsync(x.Admin, x.O);
        var res = await x.Actor.PostAsync($"/api/v1/users/{colleague}/role-assignments",
            new { roleId = x.UserViewers, allSites = false, siteIds = new[] { x.O.Org.SiteId }, reason = "R7 R2b one site" });
        Assert.True(res.IsSuccessStatusCode, $"single-site grant: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.role_assignment WHERE user_id = @u", ("u", colleague)));

        var invite = await x.Actor.PostAsync("/api/v1/users", Invite($"una.{Suffix()}@{x.O.Org.Code}.test", x.UserViewers, false, [x.O.Org.SiteId]));
        Assert.True(invite.IsSuccessStatusCode, $"single-site invitation: {(int)invite.StatusCode} {await invite.Content.ReadAsStringAsync()}");
    }

    [Fact] // CO-R7-18-AC5 (row 18, G1, Gate 3: 403 on the team-join path): joining a team whose carried grant has a site scope naming NO site is refused 403 for a site-limited administrator; no member is written (RED today: the empty list passes the ceiling and the member is added)
    public async Task CO_R7_18_AC5_GivenTeamGrantWithEmptySiteScope_WhenSiteLimitedAdministratorAddsMember_Then403()
    {
        var x = await CeilingAsync();
        var team = await TeamAsync(x.Admin, x.O);
        await R2.OkJsonAsync(await TeamGrantAsync(x.Admin, team, x.UserViewers, false, [x.O.Org.SiteId]));
        var scope = await fx.AsAppAsync(x.O.Org.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT site_scope_id FROM app.team_role_assignment WHERE team_id = @t", ("t", team)));
        // setup: the grant's named-site scope is emptied (a state no API path writes; the ceiling must not pass it vacuously)
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("DELETE FROM app.site_scope_site WHERE site_scope_id = @s", ("s", scope)));
        var mailbox = await PlainUserAsync(x.Admin, x.O);

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.Actor.PostAsync($"/api/v1/teams/{team}/members", new { userId = mailbox }));
        Assert.Equal(0L, await TeamMembersAsync(x.O, team, mailbox));
    }

    [Fact] // CO-R7-18-AC5 (row 19, G4, pin, behaviour unchanged): a team whose only grant is FUTURE-dated and above the actor's ceiling (Administrator on all sites) refuses the join 403 - the carried-grants query deliberately omits EffectiveFrom (the safe direction); control: the same team's join by the organization administrator succeeds
    public async Task CO_R7_18_AC5_GivenTeamWithOnlyFutureDatedGrantAboveCeiling_WhenSiteLimitedAdministratorAddsMember_Then403Pinned()
    {
        var x = await CeilingAsync();
        var administrator = await fx.RoleIdAsync(x.O.Org.OrgId, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Administrator);
        var team = await TeamAsync(x.Admin, x.O);
        await R2.OkJsonAsync(await TeamGrantAsync(x.Admin, team, administrator, true, null));
        // setup: the grant becomes effective only in 30 days
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.team_role_assignment SET effective_from = now() + interval '30 days' WHERE team_id = @t", ("t", team)));
        var mailbox = await PlainUserAsync(x.Admin, x.O);

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.Actor.PostAsync($"/api/v1/teams/{team}/members", new { userId = mailbox }));
        Assert.Equal(0L, await TeamMembersAsync(x.O, team, mailbox));

        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/teams/{team}/members", new { userId = mailbox }));
        Assert.Equal(1L, await TeamMembersAsync(x.O, team, mailbox));
    }

    [Fact] // CO-R7-18-AC5 (row 19): the reason for omitting EffectiveFrom is written beside the carried-grants query (TeamsAndIpAllow.cs AddMemberAsync), so a later edit cannot "fix" it silently
    public void CO_R7_18_AC5_GivenCarriedGrantsQuery_WhenRead_ThenCommentNamesWhyEffectiveFromIsOmitted()
    {
        var file = Path.Combine(BackendDir(), "src", "Wrenchwell.Modules.Identity", "TeamsAndIpAllow.cs");
        var text = File.ReadAllText(file);
        var at = text.IndexOf("var carried =", StringComparison.Ordinal);
        Assert.True(at > 0, "the carried-grants query exists");
        // the comment lines in the 14 lines above the query (and inside it) must name the omission: EffectiveFrom or future-dated
        var lines = text[..at].Split('\n').TakeLast(14).Concat(text[at..].Split('\n').Take(5)).Select(l => l.Trim()).ToList();
        var comments = string.Join(" ", lines.Where(l => l.StartsWith("//", StringComparison.Ordinal) || l.Contains("// ", StringComparison.Ordinal))
            .Select(l => l[l.IndexOf("//", StringComparison.Ordinal)..]));
        Assert.Matches(new System.Text.RegularExpressions.Regex("EffectiveFrom|future[- ]dated", System.Text.RegularExpressions.RegexOptions.IgnoreCase), comments);
    }

    private static string BackendDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Wrenchwell.sln"))) return dir.FullName;
        }

        throw new InvalidOperationException("backend/Wrenchwell.sln not found above the test output directory");
    }
}
