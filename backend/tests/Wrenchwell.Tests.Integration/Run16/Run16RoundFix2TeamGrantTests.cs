using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run16.R5Id;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 review fix round 2, OR32 (orchestrator review R5 at a8e11da8; TeamService.AssignRoleWithWarningsAsync, TeamsAndIpAllow.cs:266 at b74ea50c): the
/// members read for the training warnings filters only LeftOn == null, so a person deactivated AFTER joining (the join path refuses deactivated
/// users; deactivation leaves the membership) is warned in the grant answer and gets an identity.qualification.warning_at_grant row: misleading
/// audit content on a regulated-records surface. CONTRACT: only live members whose account is active are checked; a deactivated member gets no
/// warning and no row; an active untrained member is still warned (one row). OR31 (the per-member queries, N+1) is a performance shape: no test.
/// World: Run16RoundR5TeamGrantWarningTests (R15c.WorldAsync, regulated_records on, 2027-01-18; members attested first; Signer = a role with a sign
/// verb). Dee is deactivated through the existing users API (POST /users/{id}/deactivate) after joining.
/// </summary>
public sealed class Run16RoundFix2TeamGrantTests(TestDatabase fx)
{
    // Expected red (b74ea50c): Dee (deactivated, untrained) is still a live member, so the grant answers two warnings (Bo and Dee) and writes a
    // warning_at_grant row for Dee.
    [Fact] // OR32: team Night shift with Bo (active, untrained) and Dee (untrained, deactivated after joining); Signer granted to the team: 200, one warning (Bo), none for Dee, one row for Bo, no row for Dee, warned_count 1
    public async Task OR32_GivenDeactivatedMember_WhenSigningRoleGrantedToTeam_ThenNoWarningForThem()
    {
        var w = await R15c.WorldAsync(fx, "r16fx2-or32");
        var bo = await AttestedAsync(fx, w.X, "Bo");
        var dee = await AttestedAsync(fx, w.X, "Dee");
        var signer = await RoleAsync(w.X);
        var team = await TeamAsync(w.X.AdminA, w.X);
        await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, bo), "Bo joins");
        await R9Calc.OkAsync(await AddMemberAsync(w.X.AdminA, team, dee), "Dee joins");
        await R9Calc.OkAsync(await F4.DeactivateAsync(w.X.AdminA, dee), "Dee is deactivated after joining");
        Assert.Equal(1L, await LiveMembersAsync(fx, w.X.Org, team, dee)); // set-up control: deactivation leaves the membership (the case under review)
        Now = Day16(9);

        var answer = await R9Calc.OkAsync(await GrantTeamRoleAsync(w.X.AdminA, team, signer, w.X.South), "grant Signer to the team");

        Assert.Equal(1L, await TeamGrantsAsync(fx, w.X.Org, team, signer));
        var warning = Assert.Single(Warnings(answer));
        Assert.Equal(bo, R9Calc.G(warning, "userId"));
        Assert.Null(WarningOf(answer, dee));
        Assert.Equal(1L, await WarnRowsAsync(fx, w.X.Org, bo));
        Assert.Equal(0L, await WarnRowsAsync(fx, w.X.Org, dee));
        Assert.Equal(1L, await R15b.RowsWithAsync(fx, w.X.Org, TeamRoleGranted, "\"warned_count\": 1"));
    }
}
