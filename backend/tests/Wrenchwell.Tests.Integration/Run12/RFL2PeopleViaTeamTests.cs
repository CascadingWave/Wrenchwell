using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster L item 2 (QA29, red first; head 0f57d467): work\fixitems_r5b.txt item 2 (LOW-MEDIUM Confirmed) under ruling F1036.
/// LockoutRecordService.PeopleAsync and PackRecordPeople.AtSiteAsync join only RoleAssignment, so a person whose role at the site comes through
/// a live team membership (team_member not left, team active, team_role_assignment live, site scope covering the site - the
/// ReviewTaskService.HoldersAsync rule) is missing. QA contract (each lives here once; the Developer honours it or raises it):
/// L2a. (red) Tia (Technician of Main Plant only by a direct assignment) joins the active team "QA crew" whose Technician grant covers Plant 1:
///      she is listed (id and name) on GET /lockout-records/{id}/people, GET /pack-records/{id}/people (same lockout record) and
///      GET /pack-records/people?siteId=Plant 1&amp;recordType=lockout_record. Before she joins she is on none of them (set-up premise).
/// L2b. (guard, sibling) After her membership is removed (left_on set) she is on none of the three lists; a team grant covering Main Plant
///      only never lists its member at Plant 1.
/// L2c. (guard, cross-org) Bravo's administrator reading Alpha's record people (both record routes) gets the unknown-id 404 and Alpha's
///      Plant 1 as siteId on the site route gets the unknown-site 404; Tia's name never appears.
/// Set-up through the API (teams, members, roles: the Alpha administrator). Synthetic data only; R12Lock world, fixed instants (Mar8).
/// </summary>
public sealed class RFL2PeopleViaTeamTests(TestDatabase fx)
{
    private sealed record Job(W W, Guid Rec, Guid Tia, string TiaName);

    private async Task<Job> JobAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        var tech = await fx.RoleIdAsync(w.Org, BaselineRoles.Technician);
        var name = $"Tia {Hex(4)}";
        var tia = await fx.CreateUserWithRoleAsync(w.Org, name, $"tia.{Hex(8)}@{w.X.O.Org.Code}.test", tech, [w.X.Main]);
        return new Job(w, rec, tia, name);
    }

    /// <summary>An active team with <paramref name="member"/> and a Technician grant at <paramref name="grantSite"/>; answers (team, member row).</summary>
    private async Task<(Guid Team, Guid Member)> TeamAsync(Job j, Guid member, Guid grantSite)
    {
        var admin = j.W.X.AdminA;
        var team = R9Calc.Id(await R12Rec.CreatedAsync(await admin.PostAsync($"{R12Lock.V1}/teams", new { name = $"QA crew {Hex(6)}", description = "Press line crew (QA)", siteId = grantSite }),
            "the team"));
        var row = R9Calc.Id(await R9Calc.OkAsync(await admin.PostAsync($"{R12Lock.V1}/teams/{team}/members", new { userId = member }), "the member"));
        var tech = await fx.RoleIdAsync(j.W.Org, BaselineRoles.Technician);
        await R9Calc.OkAsync(await admin.PostAsync($"{R12Lock.V1}/teams/{team}/roles", new { roleId = tech, allSites = false, siteIds = new[] { grantSite }, reason = "Crew works the press line (QA)" }),
            "the team's Technician grant");
        return (team, row);
    }

    private static string SitePeople(Guid site) => $"{R12Lock.V1}/pack-records/people?siteId={site}&recordType={R12Lock.Type}";

    /// <summary>The three people reads by Ana (Authorized Employee at Plant 1: view, create, edit): the ids of each.</summary>
    private static async Task<List<(string Route, HashSet<Guid> Ids)>> ListsAsync(Job j)
    {
        var c = j.W.Ana.Client;
        var routes = new[] { $"{RecordPath(j.Rec)}/people", $"{R12Lock.V1}/pack-records/{j.Rec}/people", SitePeople(j.W.Site) };
        var result = new List<(string, HashSet<Guid>)>();
        foreach (var r in routes)
            result.Add((r, [.. R9Calc.Items(await R9Calc.OkAsync(await c.GetAsync(r), "Ana reads " + r)).Select(i => R9Calc.Id(i))]));
        return result;
    }

    // ================================================================================= L2a (red)

    [Fact] // L2a (red): Tia's Plant 1 role comes only through the live team -> listed on the lockout record people, the pack record people and the site people (today on none)
    public async Task L2_GivenRoleThroughLiveTeam_WhenReadingPeople_ThenListedOnAllThreeReads()
    {
        var j = await JobAsync("rfl2a");
        foreach (var (route, ids) in await ListsAsync(j)) Assert.False(ids.Contains(j.Tia), $"set-up premise: {j.TiaName} is not on {route} before joining");
        await TeamAsync(j, j.Tia, j.W.Site);
        foreach (var (route, ids) in await ListsAsync(j)) Assert.True(ids.Contains(j.Tia), $"{j.TiaName} (Technician at Plant 1 through the team) is listed on {route}");
        var body = await BodyAsync(await j.W.Ana.Client.GetAsync($"{RecordPath(j.Rec)}/people"));
        Assert.Contains(j.TiaName, body, StringComparison.Ordinal);
    }

    // ================================================================================= L2b sibling (guard)

    [Fact] // L2b (guard): the membership removed (left_on set) -> Tia on none of the three reads
    public async Task L2_Sibling_GivenEndedTeamMembership_WhenReadingPeople_ThenNotListed()
    {
        var j = await JobAsync("rfl2s");
        var (team, row) = await TeamAsync(j, j.Tia, j.W.Site);
        Now = Mar8(8);
        var removed = await j.W.X.AdminA.PostAsync($"{R12Lock.V1}/teams/{team}/members/{row}/remove", null);
        Assert.True(removed.IsSuccessStatusCode, $"remove the member: {(int)removed.StatusCode} {await BodyAsync(removed)}");
        Now = Mar9(9);
        foreach (var (route, ids) in await ListsAsync(j)) Assert.False(ids.Contains(j.Tia), $"{j.TiaName} left the team: not on {route}");
    }

    [Fact] // L2b (guard): a team grant covering Main Plant only never lists its member (Eve, no direct role at Plant 1) at Plant 1
    public async Task L2_Sibling_GivenTeamGrantAtOtherSite_WhenReadingPlant1People_ThenNotListed()
    {
        var j = await JobAsync("rfl2o");
        var tech = await fx.RoleIdAsync(j.W.Org, BaselineRoles.Technician);
        var eve = await fx.CreateUserWithRoleAsync(j.W.Org, $"Eve {Hex(4)}", $"eve.{Hex(8)}@{j.W.X.O.Org.Code}.test", tech, [j.W.X.Main]);
        await TeamAsync(j, eve, j.W.X.Main);
        foreach (var (route, ids) in await ListsAsync(j)) Assert.False(ids.Contains(eve), $"Eve's team grant is Main Plant only: not on {route}");
    }

    // ================================================================================= L2c cross-org (guard)

    [Fact] // L2c (guard, cross-org): Bravo's administrator: both record routes the unknown-id 404, the site route with Alpha's Plant 1 the unknown-site 404; Tia's name never appears
    public async Task L2_CrossOrg_GivenBravoAdministrator_WhenReadingAlphaPeople_ThenNotFoundAndNoName()
    {
        var j = await JobAsync("rfl2x");
        await TeamAsync(j, j.Tia, j.W.Site);
        var bravo = await BravoAsync(fx, "rfl2x");
        foreach (var path in new Func<Guid, string>[] { id => $"{RecordPath(id)}/people", id => $"{R12Lock.V1}/pack-records/{id}/people" })
        {
            var unknown = await NotFoundAsync(await bravo.AdminA.GetAsync(path(Guid.CreateVersion7())), "Bravo: unknown id");
            var real = await bravo.AdminA.GetAsync(path(j.Rec));
            Assert.Equal(unknown, await NotFoundAsync(real, "Bravo: Alpha's record"));
        }

        var site = await bravo.AdminA.GetAsync(SitePeople(j.W.Site));
        var text = await BodyAsync(site);
        Assert.Equal(HttpStatusCode.NotFound, site.StatusCode);
        Assert.DoesNotContain(j.TiaName, text, StringComparison.Ordinal);
        Assert.Equal(await NotFoundAsync(await bravo.AdminA.GetAsync(SitePeople(Guid.CreateVersion7())), "Bravo: unknown site"), await NotFoundAsync(await bravo.AdminA.GetAsync(SitePeople(j.W.Site)), "Bravo: Alpha's site"));
    }
}
