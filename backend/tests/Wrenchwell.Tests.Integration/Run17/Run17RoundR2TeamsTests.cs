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
/// Run 17 R2, FX17-18 (QA, red first): adding a person to a team (POST /teams/{id}/members, Teams.Edit; TeamService.AddMemberWithWarningsAsync,
/// TeamsAndIpAllow.cs:195-204 at 2fcf0ee9).
/// OR59: the loop over the team's live grants RETURNS at the first grant with training findings, so the later grants are never checked.
/// SigningGrantTrainingCheck's finding depends only on the person (one training type, their latest qualification, the organization's date), so
/// for one join every signing grant yields the same (Code, TypeName). CONTRACT read here: every live signing grant is checked (one
/// identity.qualification.warning_at_grant row per checked grant, each naming its role_id, as the check writes today), and the answer lists the
/// findings deduplicated by (Code, TypeName): one warning for the person.
/// OR66: the answer carries the person's training code, type and expiry to any actor holding teams.edit. CONTRACT: only an actor holding
/// qualifications.view gets the details (code, expiresOn); an actor without it gets a generic "training check needed" entry with no warning
/// code and no expiry date anywhere in the answer; the warning_at_grant audit row is still written (with the state) either way.
/// Actors: a custom role with teams.view/teams.edit, users.administer and the signing role's pack_records verbs (the grant ceiling at join
/// needs them), with or without qualifications.view, on all sites. World: R15c.WorldAsync (regulated_records on, 2027-01-18). Synthetic data only.
/// </summary>
public sealed class Run17RoundR2TeamsTests(TestDatabase fx)
{
    private static readonly string[] EditorPerms =
        ["teams.view", "teams.edit", "users.view", "users.administer", "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign"];

    /// <summary>A person holding only a custom team-editor role (all sites); with or without qualifications.view; their signed-in client.</summary>
    private async Task<ApiClient> EditorAsync(R9Calc.Ctx x, bool canSeeTraining)
    {
        string[] perms = canSeeTraining ? [.. EditorPerms, "qualifications.view"] : EditorPerms;
        var role = await Run2.CustodyQa.CustomRoleAsync(x.AdminA, canSeeTraining ? "R17 team ed q" : "R17 team ed", perms);
        var email = $"ted.{Guid.NewGuid():N}"[..16] + $"@{x.O.Org.Code}.test";
        await fx.CreateUserWithRoleAsync(x.Org, "Teddy Editor " + R9Calc.Hex(4), email, role);
        return await SignInAsync(fx, x.O.Org.Code, email); // the mutable-clock host (the role was made on its 2027 clock), as R9Calc.Ctx clients
    }

    /// <summary>A team carrying the signing role at South (granted by administrator A); the clock moves past the grant.</summary>
    private static async Task<(Guid Team, Guid Signer)> SigningTeamAsync(R9Calc.Ctx x)
    {
        var signer = await RoleAsync(x);
        var team = await TeamAsync(x.AdminA, x);
        await R9Calc.OkAsync(await GrantTeamRoleAsync(x.AdminA, team, signer, x.South), "Signer on the team");
        return (team, signer);
    }

    private static Task<long> WarnRolesAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.CountAsync(org, "SELECT count(DISTINCT new_value->>'role_id') FROM audit.audit_event WHERE action = @a AND entity_id = @u", ("a", WarningAtGrant), ("u", user));

    [Fact] // FX17-18 / OR59 (red first): the team carries two signing roles; untrained Bo joins: both grants are checked (two warning_at_grant rows naming both roles) and the answer holds ONE warning (deduplicated by code and type)
    public async Task FX17_18_OR59_GivenTwoSigningGrants_WhenUntrainedMemberJoins_ThenEveryGrantCheckedAndOneDedupedWarning()
    {
        var w = await R15c.WorldAsync(fx, "r17-r2-tm1");
        var bo = await AttestedAsync(fx, w.X, "Bo");
        var (team, signerA) = await SigningTeamAsync(w.X);
        var signerB = await RoleAsync(w.X, "view", "sign");
        Assert.NotEqual(signerA, signerB);
        await R9Calc.OkAsync(await GrantTeamRoleAsync(w.X.AdminA, team, signerB, w.X.South), "a second signing role on the team");
        Now = Day16(9);

        var answer = await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, bo), "Bo joins the team with two signing roles");

        Assert.Equal(1L, await LiveMembersAsync(fx, w.X.Org, team, bo));
        var warning = Assert.Single(Warnings(answer));
        Assert.Equal(bo, R9Calc.G(warning, "userId"));
        Assert.Equal(TrainingMissing, R9Calc.S(warning, "code"));
        Assert.Equal(TrainingType, R9Calc.S(warning, "typeName"));
        Assert.Equal(2L, await WarnRowsAsync(fx, w.X.Org, bo)); // today 1: the loop returned at the first grant
        Assert.Equal(2L, await WarnRolesAsync(fx, w.X.Org, bo));
    }

    [Fact] // FX17-18 / OR66 (red first): an actor with teams.edit but WITHOUT qualifications.view adds lapsed Cy: 200, Cy joins, the answer says a training check is needed with no warning code and no expiry date; the warning_at_grant row is still written with the state
    public async Task FX17_18_OR66_GivenActorWithoutTrainingView_WhenLapsedMemberAdded_ThenGenericWarningWithoutCodeOrExpiry()
    {
        var w = await R15c.WorldAsync(fx, "r17-r2-tm2");
        var type = await TrainingTypeAsync(fx, w.X.Org);
        var cy = await AttestedAsync(fx, w.X, "Cy");
        await LapsedAsync(w.X, type, cy);
        var (team, _) = await SigningTeamAsync(w.X);
        Now = Day16(9);
        var editor = await EditorAsync(w.X, canSeeTraining: false);

        var res = await AddMemberAsync(editor, team, cy);
        var raw = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"the editor adds Cy: {(int)res.StatusCode} {raw}");
        Assert.Equal(1L, await LiveMembersAsync(fx, w.X.Org, team, cy));

        Assert.DoesNotContain("ers_training", raw, StringComparison.OrdinalIgnoreCase); // no training state code
        Assert.DoesNotContain("2027-01-11", raw, StringComparison.Ordinal); // no expiry date
        var answer = (JsonNode.Parse(raw) as JsonObject)!;
        foreach (var x in Warnings(answer))
        {
            Assert.Null(R9Calc.S(x, "code") is { } c && c != "null" ? c : null);
            Assert.Null(R9Calc.S(x, "expiresOn") is { } e && e != "null" ? e : null);
        }

        Assert.Contains("training", raw, StringComparison.OrdinalIgnoreCase); // the generic "training check needed" is still said
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.X.Org, WarningAtGrant, cy)); // the audit row is still written
        Assert.Equal(1L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @u AND new_value->>'state' = @s",
            ("a", WarningAtGrant), ("u", cy), ("s", TrainingExpired)));
    }

    [Fact] // FX17-18 / OR66 (control, expected green): an actor WITH qualifications.view adds lapsed Dee: the warning carries ers_training_expired, the type and expiresOn 2027-01-11
    public async Task FX17_18_OR66_GivenActorWithTrainingView_WhenLapsedMemberAdded_ThenDetails()
    {
        var w = await R15c.WorldAsync(fx, "r17-r2-tm3");
        var type = await TrainingTypeAsync(fx, w.X.Org);
        var dee = await AttestedAsync(fx, w.X, "Dee");
        await LapsedAsync(w.X, type, dee);
        var (team, _) = await SigningTeamAsync(w.X);
        Now = Day16(9);
        var editor = await EditorAsync(w.X, canSeeTraining: true);

        var answer = await R9Calc.OkAsync(await AddMemberAsync(editor, team, dee), "the editor with the training view adds Dee");
        var warning = Assert.Single(Warnings(answer));
        Assert.Equal(dee, R9Calc.G(warning, "userId"));
        Assert.Equal(TrainingExpired, R9Calc.S(warning, "code"));
        Assert.Equal(TrainingType, R9Calc.S(warning, "typeName"));
        Assert.Equal("2027-01-11", R9Calc.S(warning, "expiresOn"));
        Assert.Equal(1L, await WarnRowsAsync(fx, w.X.Org, dee));
    }

    [Fact] // FX17-18 (isolation with a control): Bravo's administrator adds a Bravo person to Alpha's signing team id: 404, no member, no warning row in either organization; control: Alpha's administrator adds Alpha's person, 200
    public async Task FX17_18_GivenOtherOrgTeamId_WhenMemberPosted_Then404()
    {
        var w = await R15c.WorldAsync(fx, "r17-r2-tm4a");
        var b = await R15c.WorldAsync(fx, "r17-r2-tm4b");
        var (team, _) = await SigningTeamAsync(w.X);
        var gus = await AttestedAsync(fx, b.X, "Gus");
        var eli = await AttestedAsync(fx, w.X, "Eli");
        Now = Day16(9);

        Assert.Equal(HttpStatusCode.NotFound, (await AddMemberAsync(b.X.AdminA, team, gus)).StatusCode);
        Assert.Equal(0L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.team_member WHERE team_id = @t", ("t", team)));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, w.X.Org, WarningAtGrant));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, b.X.Org, WarningAtGrant));
        await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, eli), "control: Alpha adds Eli");
        Assert.Equal(1L, await LiveMembersAsync(fx, w.X.Org, team, eli));
    }

    [Fact] // FX17-18 (replay): the same join replayed with its operation id answers the first result (same membership id, same warning), one live membership, one checked grant row
    public async Task FX17_18_GivenMemberAdd_WhenReplayedWithSameOperationId_ThenOneMembership()
    {
        var w = await R15c.WorldAsync(fx, "r17-r2-tm5");
        var bo = await AttestedAsync(fx, w.X, "Bo");
        var (team, _) = await SigningTeamAsync(w.X);
        Now = Day16(9);
        var op = Guid.NewGuid().ToString();

        var first = await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, bo, op), "Bo joins");
        var replay = await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, bo, op), "replayed join");

        Assert.Equal(R9Calc.G(first, "id"), R9Calc.G(replay, "id"));
        Assert.Equal(TrainingMissing, R9Calc.S(Assert.Single(Warnings(first)), "code"));
        Assert.Equal(TrainingMissing, R9Calc.S(Assert.Single(Warnings(replay)), "code"));
        Assert.Equal(1L, await LiveMembersAsync(fx, w.X.Org, team, bo));
        Assert.Equal(1L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.team_member WHERE team_id = @t AND user_id = @u", ("t", team), ("u", bo)));
        Assert.Equal(1L, await WarnRowsAsync(fx, w.X.Org, bo));
    }
}
