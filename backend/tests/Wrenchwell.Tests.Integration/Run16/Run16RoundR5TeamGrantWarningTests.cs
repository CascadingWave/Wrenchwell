using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run16.R5Id;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-42 (R4 note, ruling RS-R5-6): granting a role that holds a sign verb to a TEAM, or adding a person to a team that already
/// carries such a role, answers the same advisory e-record training warning as a direct grant (SigningGrantTrainingCheck.CheckAsync), per affected
/// person, and writes one identity.qualification.warning_at_grant row per warned person; never a block. Today TeamService.AssignRoleAsync and
/// AddMemberAsync never call the check and answer { id } only (TeamsAndIpAllow.cs). Contract (R5Id): POST /teams/{id}/roles answers
/// { id, warnings: [{ userId, name, code, typeName, expiresOn }], more }; POST /teams/{id}/members answers { id, warnings: [...] };
/// team.role_granted's payload gains warned_count. World: R15c.WorldAsync (regulated_records on, 2027-01-18); members are attested first (the
/// attestation guard REC-25 is not under test here). Red first: AC1, AC2, AC4; AC3 cases are pins (no warnings today either).
/// Not tested here (reason): the 50-person cap with the "more" count (51 attested members is a volume set-up beyond the ceiling of this slice;
/// the cap is a pure slice of the answer list and is pinned by the frontend spec's "more" line).
/// </summary>
public sealed class Run16RoundR5TeamGrantWarningTests(TestDatabase fx)
{
    [Fact] // FX16-42-AC1 (red first): team Night shift with Ana (valid training) and Bo (none); Signer (pack_records.sign) granted to the team: 200, the grant exists, one warning for Bo (ers_training_missing, his userId and name, the type name), none for Ana, one warning_at_grant row for Bo, none for Ana, more 0, team.role_granted carries warned_count 1
    public async Task FX16_42_AC1_GivenTeamWithUntrainedMember_WhenSigningRoleGranted_ThenWarningForThatMember()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-tg1");
        var type = await TrainingTypeAsync(fx, w.X.Org);
        var ana = await AttestedAsync(fx, w.X, "Ana");
        var bo = await AttestedAsync(fx, w.X, "Bo");
        await TrainedAsync(w.X, type, ana);
        var signer = await RoleAsync(w.X);
        var team = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, ana), "Ana joins");
        await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, bo), "Bo joins");
        Now = Day16(9);

        var answer = await R9Calc.OkAsync(await GrantTeamRoleAsync(w.X.AdminA, team, signer, w.X.South), "grant Signer to the team");

        Assert.Equal(1L, await TeamGrantsAsync(fx, w.X.Org, team, signer));
        Assert.NotNull(R9Calc.G(answer, "id"));
        var warning = Assert.Single(Warnings(answer));
        Assert.Equal(bo, R9Calc.G(warning, "userId"));
        Assert.Equal(TrainingMissing, R9Calc.S(warning, "code"));
        Assert.Equal(TrainingType, R9Calc.S(warning, "typeName"));
        Assert.Contains("Bo", R9Calc.S(warning, "name") ?? string.Empty, StringComparison.Ordinal);
        Assert.Null(WarningOf(answer, ana));
        Assert.Equal("0", R9Calc.S(answer, "more"));
        Assert.Equal(1L, await WarnRowsAsync(fx, w.X.Org, bo));
        Assert.Equal(0L, await WarnRowsAsync(fx, w.X.Org, ana));
        Assert.Equal(1L, await R15b.RowsWithAsync(fx, w.X.Org, TeamRoleGranted, "\"warned_count\": 1"));
    }

    [Fact] // FX16-42-AC2 (red first): the team already carries Signer; Cy (attested, training expired 2027-01-11) is added: 200, Cy is a live member, one warning ers_training_expired with expiresOn 2027-01-11 and Cy's userId, one warning_at_grant row for Cy
    public async Task FX16_42_AC2_GivenTeamWithSigningRole_WhenLapsedMemberJoins_ThenExpiredWarning()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-tg2");
        var type = await TrainingTypeAsync(fx, w.X.Org);
        var cy = await AttestedAsync(fx, w.X, "Cy");
        await LapsedAsync(w.X, type, cy);
        var signer = await RoleAsync(w.X);
        var team = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await GrantTeamRoleAsync(w.X.AdminA, team, signer, w.X.South), "Signer on the empty team");
        Now = Day16(9);

        var answer = await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, cy), "Cy joins the signing team");

        Assert.Equal(1L, await LiveMembersAsync(fx, w.X.Org, team, cy));
        var warning = Assert.Single(Warnings(answer));
        Assert.Equal(cy, R9Calc.G(warning, "userId"));
        Assert.Equal(TrainingExpired, R9Calc.S(warning, "code"));
        Assert.Equal("2027-01-11", R9Calc.S(warning, "expiresOn"));
        Assert.Equal(1L, await WarnRowsAsync(fx, w.X.Org, cy));
    }

    [Fact] // FX16-42-AC2 (control): a trained person joins the signing team: no warning, no row; a person joins a team with no role: no warning
    public async Task FX16_42_AC2_GivenTrainedOrNoRole_WhenMemberJoins_ThenNoWarning()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-tg2c");
        var type = await TrainingTypeAsync(fx, w.X.Org);
        var dee = await AttestedAsync(fx, w.X, "Dee");
        await TrainedAsync(w.X, type, dee);
        var eli = await AttestedAsync(fx, w.X, "Eli");
        var signing = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await GrantTeamRoleAsync(w.X.AdminA, signing, await RoleAsync(w.X), w.X.South), "Signer on the team");
        var plain = await TeamAsync(w.X.AdminA, w.X, "Day shift");
        Now = Day16(9);

        Assert.Empty(Warnings(await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, signing, dee), "trained Dee joins")));
        Assert.Empty(Warnings(await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, plain, eli), "Eli joins a team with no role")));
        Assert.Equal(0L, await WarnRowsAsync(fx, w.X.Org, dee) + await WarnRowsAsync(fx, w.X.Org, eli));
    }

    [Fact] // FX16-42-AC3 (pin): a role without a sign verb granted to a team with untrained Bo: no warnings, no row, the grant exists
    public async Task FX16_42_AC3_GivenRoleWithoutSignVerb_WhenGrantedToTeam_ThenNoWarning()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-tg3v");
        var bo = await AttestedAsync(fx, w.X, "Bo");
        var viewer = await RoleAsync(w.X, "view");
        var team = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, bo), "Bo joins");
        Now = Day16(9);

        var answer = await R9Calc.OkAsync(await GrantTeamRoleAsync(w.X.AdminA, team, viewer, w.X.South), "grant a view role to the team");
        Assert.Empty(Warnings(answer));
        Assert.Equal(1L, await TeamGrantsAsync(fx, w.X.Org, team, viewer));
        Assert.Equal(0L, await WarnRowsAsync(fx, w.X.Org, bo));
    }

    [Fact] // FX16-42-AC3 (pin): regulated_records off: Signer granted to a team with untrained Bo, then untrained Fay joins: no warnings, no rows
    public async Task FX16_42_AC3_GivenPackOff_WhenSigningRoleGrantedAndMemberJoins_ThenNoWarning()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-tg3o", rrOn: false);
        var bo = await AttestedAsync(fx, w.X, "Bo", attest: false);
        var fay = await AttestedAsync(fx, w.X, "Fay", attest: false);
        var team = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, bo), "Bo joins");
        Now = Day16(9);

        Assert.Empty(Warnings(await R9Calc.OkAsync(await GrantTeamRoleAsync(w.X.AdminA, team, await RoleAsync(w.X), w.X.South), "Signer with the pack off")));
        Assert.Empty(Warnings(await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, fay), "Fay joins with the pack off")));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, w.X.Org, WarningAtGrant));
    }

    [Fact] // FX16-42-AC3 (isolation with a control): Bravo's administrator posts a role grant and a member to Alpha's team id: 404 both, no grant, no member, no warning row in Alpha; control: Alpha's administrator grants, 200
    public async Task FX16_42_AC3_GivenBravoAdministrator_WhenPostingToAlphaTeam_Then404()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-tg3i");
        var b = await R15c.WorldAsync(fx, "r16-r5-tg3ib");
        var bo = await AttestedAsync(fx, w.X, "Bo");
        var signer = await RoleAsync(w.X);
        var team = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, bo), "Bo joins");
        var bravoPerson = await AttestedAsync(fx, b.X, "Gus");
        Now = Day16(9);

        Assert.Equal(HttpStatusCode.NotFound, (await GrantTeamRoleAsync(b.X.AdminA, team, await RoleAsync(b.X), b.X.South)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AddMemberAsync(b.X.AdminA, team, bravoPerson)).StatusCode);
        Assert.Equal(0L, await TeamGrantsAsync(fx, w.X.Org, team, signer));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, w.X.Org, WarningAtGrant));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, b.X.Org, WarningAtGrant));
        await R9Calc.OkAsync(await GrantTeamRoleAsync(w.X.AdminA, team, signer, w.X.South), "control: Alpha grants");
    }

    [Fact] // FX16-42 (negative, unauthorized): a South technician (no users.administer) grants Signer to the team: 403, no grant, no warning row
    public async Task FX16_42_Negative_GivenNoAdminister_WhenGrantingTeamRole_Then403()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-tgn");
        var bo = await AttestedAsync(fx, w.X, "Bo");
        var signer = await RoleAsync(w.X);
        var team = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, bo), "Bo joins");
        Now = Day16(9);

        Assert.Equal(HttpStatusCode.Forbidden, (await GrantTeamRoleAsync(w.X.SouthTech, team, signer, w.X.South)).StatusCode);
        Assert.Equal(0L, await TeamGrantsAsync(fx, w.X.Org, team, signer));
        Assert.Equal(0L, await WarnRowsAsync(fx, w.X.Org, bo));
    }

    [Fact] // FX16-42-AC4 (replay, red first: the warning is new): the team grant replayed with its operation id answers the first result (same grant id and warning), one grant, one warning_at_grant row for Bo
    public async Task FX16_42_AC4_GivenTeamGrant_WhenReplayed_ThenOneGrantOneWarningRow()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-tg4");
        var bo = await AttestedAsync(fx, w.X, "Bo");
        var signer = await RoleAsync(w.X);
        var team = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, bo), "Bo joins");
        Now = Day16(9);
        var op = Guid.NewGuid().ToString();

        var first = await R9Calc.OkAsync(await GrantTeamRoleAsync(w.X.AdminA, team, signer, w.X.South, op), "grant");
        var replay = await R9Calc.OkAsync(await GrantTeamRoleAsync(w.X.AdminA, team, signer, w.X.South, op), "replayed grant");

        Assert.Equal(R9Calc.G(first, "id"), R9Calc.G(replay, "id"));
        Assert.Equal(TrainingMissing, R9Calc.S(Assert.Single(Warnings(first)), "code"));
        Assert.Equal(TrainingMissing, R9Calc.S(Assert.Single(Warnings(replay)), "code"));
        Assert.Equal(1L, await TeamGrantsAsync(fx, w.X.Org, team, signer));
        Assert.Equal(1L, await WarnRowsAsync(fx, w.X.Org, bo));
    }
}
