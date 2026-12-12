using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run16.R5Id;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 Gate 4 Compliance/Security finding CSE16-2 (TeamService.AddMemberWithWarningsAsync, TeamsAndIpAllow.cs:126-200 at db32fb75; POST
/// /teams/{id}/members requires only teams.edit): the concern is that a teams.edit holder without qualifications.view and without
/// users.administer reads another person's training details (code, typeName, expiresOn) in the join answer.
/// GROUNDING AT db32fb75 (does not reproduce): the warnings are computed only from the team's carried grants (live or future-dated), and a join
/// onto a team carrying any grant is refused before the member is written: (1) a live grant needs users.administer (TeamsAndIpAllow.cs:143-150,
/// 403 "This team carries roles; adding a member needs the users administer permission."), and (2) every carried grant, future-dated included, goes
/// through GrantCeiling.EnsureRoleWithinAsync (TeamsAndIpAllow.cs:155-171), which requires users.administer on every site of the grant
/// (GrantCeiling.cs:26-29). So a caller who receives a warning always holds users.administer at the grant's sites, and under the stated contract
/// (users.administer OR qualifications.view gets the full warning) no answer changes. R6fAccessFixTests R6f_F3 already pins the 403 for a
/// teams.edit-only editor (without asserting the body).
/// This file adds one PIN (green at db32fb75) for the disclosure itself: a teams.edit holder (at South, the team's site) without users.administer
/// and without qualifications.view adds untrained Bo to a team carrying Signer: 403 (the users.administer guard runs before the ceiling and before
/// the warnings), the body carries no training code, type name, expiresOn or warnings, Bo is not a member, no warning_at_grant row. (The editor
/// holds no sign verb: a role with pack_records.sign would itself need the identity attestation set-up, not under test here.)
/// World: Run16RoundR5TeamGrantWarningTests (R15c.WorldAsync, regulated_records on; members attested first; Signer = R3Sig.RoleAsync default verbs).
/// </summary>
public sealed class Run16RoundFix3TeamWarningTests(TestDatabase fx)
{
    // Pin (green at db32fb75): see the summary; a red here means the join no longer refuses a caller without users.administer and the warning
    // redaction contract of CSE16-2 becomes observable (then the answer must carry no code/typeName/expiresOn beyond ers_training_attention).
    [Fact] // CSE16-2 (pin, security): teams.edit at South, no users.administer, no qualifications.view; adds untrained Bo to a team carrying Signer: 403, no training detail in the body, Bo not a member, no warning_at_grant row
    public async Task CSE16_2_GivenTeamsEditWithoutAdminister_WhenAddingToSigningTeam_Then403AndNoTrainingDetail()
    {
        var w = await R15c.WorldAsync(fx, "r16fx3-cse2");
        await TrainingTypeAsync(fx, w.X.Org);
        var bo = await AttestedAsync(fx, w.X, "Bo");
        var signer = await RoleAsync(w.X);
        var team = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await GrantTeamRoleAsync(w.X.AdminA, team, signer, w.X.South), "Signer on the team");
        var editor = await R4P.PersonAsync(fx, w.X, "Tia", [w.X.South], "teams.view", "teams.edit");
        Now = Day16(9);

        var res = await AddMemberAsync(editor.Client, team, bo);
        var body = await res.Content.ReadAsStringAsync();

        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"a join onto a signing team without users.administer is refused 403: {(int)res.StatusCode} {body}");
        foreach (var leak in new[] { TrainingMissing, TrainingExpired, TrainingType, "typeName", "expiresOn", "warnings" })
            Assert.DoesNotContain(leak, body, StringComparison.Ordinal);
        Assert.Equal(0L, await LiveMembersAsync(fx, w.X.Org, team, bo));
        Assert.Equal(0L, await WarnRowsAsync(fx, w.X.Org, bo));
    }
}
