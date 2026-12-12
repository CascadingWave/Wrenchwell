using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run16.R5Id;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R2 fix round (orchestrator review, QA red first; tests only, grounded at c337c588). RS privacy, conservative.
/// Item 3 (TeamsAndIpAllow.cs:211-213, AddMemberWithWarningsAsync, OR66): the qualifications.view gate reads access.ForUserAsync(actor).Has(...),
///      which is true when the actor holds qualifications.view at ANY site. CONTRACT: PER SITE: the training details (code, type, expiry) are shown
///      only when the actor holds qualifications.view at EVERY site of the warned grants (an all-sites grant needs it on all sites); otherwise the
///      generic "Training check needed" entry (no code, no expiry).
/// Item 6 (TeamsAndIpAllow.cs:~285-290, AssignRoleWithWarningsAsync, pre-existing): the warnings of a team role grant carry every member's training
///      code and expiry to any teams.edit holder (no gate at all). CONTRACT: the same per-site gate as item 3, at the grant's sites.
/// Actors: a custom team-editor role on ALL sites (teams.view/edit, users.view/administer, the signing role's pack_records verbs for the grant
/// ceiling) WITHOUT qualifications.view, plus (optionally) a second role holding qualifications.view (and users.view) assigned at ONE site only.
/// World: R15c.WorldAsync (sites Main Plant and South, regulated_records on). Synthetic data only.
/// </summary>
public sealed class Run17RoundR2FixTeamsTests(TestDatabase fx)
{
    private static readonly string[] EditorPerms =
        ["teams.view", "teams.edit", "users.view", "users.administer", "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign"];

    /// <summary>A team editor (all sites, no qualifications.view) holding qualifications.view only at <paramref name="trainingSite"/>; their client.</summary>
    private async Task<ApiClient> EditorAsync(R9Calc.Ctx x, Guid trainingSite)
    {
        var role = await Run2.CustodyQa.CustomRoleAsync(x.AdminA, "R17F team ed", EditorPerms);
        var email = $"tef.{Guid.NewGuid():N}"[..16] + $"@{x.O.Org.Code}.test";
        var user = await fx.CreateUserWithRoleAsync(x.Org, "Tess Editor " + R9Calc.Hex(4), email, role);
        var view = await Run2.CustodyQa.CustomRoleAsync(x.AdminA, "R17F qual view", "qualifications.view", "users.view");
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"{Users}/{user}/role-assignments",
            new { roleId = view, allSites = false, siteIds = new[] { trainingSite }, reason = "QA R17 fix: training view at one site" }), "qualifications.view at one site");
        return await SignInAsync(fx, x.O.Org.Code, email);
    }

    private static Task<HttpResponseMessage> GrantAllSitesAsync(ApiClient admin, Guid team, Guid role) =>
        R9Calc.OpPostAsync(admin, $"{Teams}/{team}/roles", new { roleId = role, allSites = true, siteIds = (Guid[]?)null, reason = "All-site signers (QA R17 fix)" });

    /// <summary>The answer carries no training state: no ers_training code, no expiry date, every warning without code and expiresOn.</summary>
    private static void AssertGeneric(string raw)
    {
        Assert.DoesNotContain("ers_training", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("2027-01-11", raw, StringComparison.Ordinal);
        foreach (var w in Warnings((JsonNode.Parse(raw) as JsonObject)!))
        {
            Assert.Null(R9Calc.S(w, "code") is { } c && c != "null" ? c : null);
            Assert.Null(R9Calc.S(w, "expiresOn") is { } e && e != "null" ? e : null);
        }

        Assert.Contains("training", raw, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertDetails(JsonObject answer, Guid user)
    {
        var warning = WarningOf(answer, user);
        Assert.NotNull(warning);
        Assert.Equal(TrainingExpired, R9Calc.S(warning!, "code"));
        Assert.Equal(TrainingType, R9Calc.S(warning!, "typeName"));
        Assert.Equal("2027-01-11", R9Calc.S(warning!, "expiresOn"));
    }

    private static async Task<string> RawOkAsync(HttpResponseMessage res, string what)
    {
        var raw = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: {(int)res.StatusCode} {raw}");
        return raw;
    }

    // ============================================================================ item 3: adding a member (OR66 per site)

    // Expected red (c337c588): the actor holds qualifications.view at Main Plant, so Has(...) is true and the answer carries ers_training_expired
    // and 2027-01-11 for a grant at South.
    [Fact] // item 3 (red first): the team's signing grant is at South; the actor holds qualifications.view at Main Plant only; adding lapsed Cy: 200, Cy joins, the answer is the generic training check (no code, no expiry); the warning_at_grant row is still written
    public async Task R2Fix_Item3_GivenTrainingViewAtOtherSite_WhenMemberAdded_ThenGenericWarning()
    {
        var w = await R15c.WorldAsync(fx, "r17-r2f-tm1");
        var type = await TrainingTypeAsync(fx, w.X.Org);
        var cy = await AttestedAsync(fx, w.X, "Cy");
        await LapsedAsync(w.X, type, cy);
        var signer = await RoleAsync(w.X);
        var team = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await GrantTeamRoleAsync(w.X.AdminA, team, signer, w.X.South), "Signer at South on the team");
        Now = Day16(9);
        var editor = await EditorAsync(w.X, w.X.Main);

        var raw = await RawOkAsync(await AddMemberAsync(editor, team, cy), "the editor adds Cy");

        Assert.Equal(1L, await LiveMembersAsync(fx, w.X.Org, team, cy));
        AssertGeneric(raw);
        Assert.Equal(1L, await WarnRowsAsync(fx, w.X.Org, cy));
    }

    // Expected red (c337c588): qualifications.view at South satisfies Has(...) although the warned grant covers every site.
    [Fact] // item 3 (red first): the team's signing grant is ALL SITES; the actor holds qualifications.view at South only (not on all sites): the answer is the generic training check
    public async Task R2Fix_Item3_GivenAllSitesGrantAndTrainingViewAtOneSite_WhenMemberAdded_ThenGenericWarning()
    {
        var w = await R15c.WorldAsync(fx, "r17-r2f-tm2");
        var type = await TrainingTypeAsync(fx, w.X.Org);
        var cy = await AttestedAsync(fx, w.X, "Cy");
        await LapsedAsync(w.X, type, cy);
        var signer = await RoleAsync(w.X);
        var team = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await GrantAllSitesAsync(w.X.AdminA, team, signer), "Signer on all sites on the team");
        Now = Day16(9);
        var editor = await EditorAsync(w.X, w.X.South);

        var raw = await RawOkAsync(await AddMemberAsync(editor, team, cy), "the editor adds Cy");

        Assert.Equal(1L, await LiveMembersAsync(fx, w.X.Org, team, cy));
        AssertGeneric(raw);
    }

    [Fact] // item 3 (control, green today and after): the grant is at South and the actor holds qualifications.view at South: the answer carries ers_training_expired, the type and expiresOn 2027-01-11
    public async Task R2Fix_Item3_GivenTrainingViewAtGrantSite_WhenMemberAdded_ThenDetails()
    {
        var w = await R15c.WorldAsync(fx, "r17-r2f-tm3");
        var type = await TrainingTypeAsync(fx, w.X.Org);
        var dee = await AttestedAsync(fx, w.X, "Dee");
        await LapsedAsync(w.X, type, dee);
        var signer = await RoleAsync(w.X);
        var team = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await GrantTeamRoleAsync(w.X.AdminA, team, signer, w.X.South), "Signer at South on the team");
        Now = Day16(9);
        var editor = await EditorAsync(w.X, w.X.South);

        var answer = await R9Calc.OkAsync(await AddMemberAsync(editor, team, dee), "the editor adds Dee");

        AssertDetails(answer, dee);
    }

    // ============================================================================ item 6: granting a role to a team (same per-site gate)

    // Expected red (c337c588): AssignRoleWithWarningsAsync has no gate: the answer carries ers_training_expired and 2027-01-11.
    [Fact] // item 6 (red first): lapsed Cy is a member; the actor (qualifications.view at Main Plant only) grants the signing role at South to the team: 200, the grant exists, the answer has no training code or expiry; the warning_at_grant row is still written
    public async Task R2Fix_Item6_GivenTrainingViewAtOtherSite_WhenTeamRoleGranted_ThenGenericWarning()
    {
        var w = await R15c.WorldAsync(fx, "r17-r2f-tg1");
        var type = await TrainingTypeAsync(fx, w.X.Org);
        var cy = await AttestedAsync(fx, w.X, "Cy");
        await LapsedAsync(w.X, type, cy);
        var signer = await RoleAsync(w.X);
        var team = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, cy), "Cy joins (no roles yet)");
        Now = Day16(9);
        var editor = await EditorAsync(w.X, w.X.Main);

        var raw = await RawOkAsync(await GrantTeamRoleAsync(editor, team, signer, w.X.South), "the editor grants Signer at South");

        Assert.Equal(1L, await TeamGrantsAsync(fx, w.X.Org, team, signer));
        AssertGeneric(raw);
        Assert.Equal(1L, await WarnRowsAsync(fx, w.X.Org, cy));
    }

    [Fact] // item 6 (control, green today and after): the actor holds qualifications.view at South (the grant's site): the answer carries Cy's code, type and expiry
    public async Task R2Fix_Item6_GivenTrainingViewAtGrantSite_WhenTeamRoleGranted_ThenDetails()
    {
        var w = await R15c.WorldAsync(fx, "r17-r2f-tg2");
        var type = await TrainingTypeAsync(fx, w.X.Org);
        var cy = await AttestedAsync(fx, w.X, "Cy");
        await LapsedAsync(w.X, type, cy);
        var signer = await RoleAsync(w.X);
        var team = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, cy), "Cy joins (no roles yet)");
        Now = Day16(9);
        var editor = await EditorAsync(w.X, w.X.South);

        var answer = await R9Calc.OkAsync(await GrantTeamRoleAsync(editor, team, signer, w.X.South), "the editor grants Signer at South");

        AssertDetails(answer, cy);
    }
}
