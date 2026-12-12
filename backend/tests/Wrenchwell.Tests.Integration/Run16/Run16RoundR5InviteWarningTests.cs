using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run16.R5Id;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-43 (R4 note, ruling RS-R5-6): an invitation that attaches a role holding a sign verb answers the advisory training warning for
/// the invited person (a new account has no qualification, so ers_training_missing) and writes one identity.qualification.warning_at_grant row
/// (entity app_user, the invited person); never a block; the attestation skip for invitations (F1640) is unchanged. Today AssignCoreAsync skips the
/// check for invitations (UserAndRoleServices.cs: invitation ? [] : training.CheckAsync) and InviteUserResult has no warnings. Contract (R5Id):
/// InviteUserResult gains optional Warnings (JSON warnings: [{ code, typeName, expiresOn }]). The users import (InviteAsync with importBatchId)
/// writes the same row per invited signer. World: R15c.WorldAsync (regulated_records on, 2027-01-18). Red first: AC1 and AC3; AC2 is a pin.
/// </summary>
public sealed class Run16RoundR5InviteWarningTests(TestDatabase fx)
{
    private static string Email(R9Calc.Ctx x, string who) => $"{who.ToLowerInvariant()}.{R9Calc.Hex(8)}@{x.O.Org.Code}.test";

    private static Task<HttpResponseMessage> InviteAsync(ApiClient admin, R9Calc.Ctx x, string email, Guid? role, string? op = null) =>
        R9Calc.OpPostAsync(admin, Users, role is null
            ? new { fullName = "Ivy Invitee", email, roleId = (Guid?)null, allSites = false, siteIds = Array.Empty<Guid>(), reason = (string?)null }
            : new { fullName = "Ivy Invitee", email, roleId = role, allSites = false, siteIds = new[] { x.South }, reason = (string?)"Invited as a signer (QA)" }, op);

    private Task<Guid> UserIdAsync(Guid org, string email) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.app_user WHERE email = @e", ("e", email)));

    private Task<long> InvitationsAsync(Guid org, string email) => fx.CountAsync(org, "SELECT count(*) FROM app.invitation WHERE email = @e", ("e", email));

    [Fact] // FX16-43-AC1 (red first): an invitation with Signer (pack_records.sign) attached at South: 201, the invitation exists, one warning ers_training_missing naming the type, one warning_at_grant row for the invited person; the invited person is not attested and is not refused (F1640 skip unchanged)
    public async Task FX16_43_AC1_GivenSigningRole_WhenInvited_ThenMissingWarningAndAuditRow()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-iw1");
        var signer = await RoleAsync(w.X);
        Now = Day16(9);
        var email = Email(w.X, "ivy");

        var res = await InviteAsync(w.X.AdminA, w.X, email, signer);
        var answer = await R9Calc.OkAsync(res, "invite with Signer");

        Assert.Equal(1L, await InvitationsAsync(w.X.Org, email));
        var ivy = await UserIdAsync(w.X.Org, email);
        Assert.Equal(ivy, R9Calc.G(answer, "userId"));
        var warning = Assert.Single(Warnings(answer));
        Assert.Equal(TrainingMissing, R9Calc.S(warning, "code"));
        Assert.Equal(TrainingType, R9Calc.S(warning, "typeName"));
        Assert.Equal(1L, await WarnRowsAsync(fx, w.X.Org, ivy));
        Assert.Equal(1L, await R15b.AssignmentsAsync(fx, w.X.Org, ivy, signer));
    }

    [Fact] // FX16-43-AC2 (pin): an invitation without a role and one with a role without a sign verb: no warnings (absent or empty), no warning_at_grant row
    public async Task FX16_43_AC2_GivenNoRoleOrNonSigningRole_WhenInvited_ThenNoWarning()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-iw2");
        var viewer = await RoleAsync(w.X, "view");
        Now = Day16(9);
        var plainEmail = Email(w.X, "noel");
        var viewEmail = Email(w.X, "vera");

        Assert.Empty(Warnings(await R9Calc.OkAsync(await InviteAsync(w.X.AdminA, w.X, plainEmail, null), "invite without a role")));
        Assert.Empty(Warnings(await R9Calc.OkAsync(await InviteAsync(w.X.AdminA, w.X, viewEmail, viewer), "invite with a view role")));
        Assert.Equal(0L, await WarnRowsAsync(fx, w.X.Org, await UserIdAsync(w.X.Org, plainEmail)));
        Assert.Equal(0L, await WarnRowsAsync(fx, w.X.Org, await UserIdAsync(w.X.Org, viewEmail)));
    }

    [Fact] // FX16-43-AC2 (pin, pack off): regulated_records off: an invitation with Signer answers no warning and writes no row
    public async Task FX16_43_AC2_GivenPackOff_WhenInvitedWithSigningRole_ThenNoWarning()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-iw2o", rrOn: false);
        var signer = await RoleAsync(w.X);
        Now = Day16(9);
        var email = Email(w.X, "olga");
        Assert.Empty(Warnings(await R9Calc.OkAsync(await InviteAsync(w.X.AdminA, w.X, email, signer), "invite with the pack off")));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, w.X.Org, WarningAtGrant));
    }

    [Fact] // FX16-43 (negative, unauthorized): a South technician (no users.create) invites with Signer: 403, no person, no invitation, no warning row
    public async Task FX16_43_Negative_GivenNoUsersCreate_WhenInviting_Then403()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-iwn");
        var signer = await RoleAsync(w.X);
        Now = Day16(9);
        var email = Email(w.X, "nate");
        Assert.Equal(HttpStatusCode.Forbidden, (await InviteAsync(w.X.SouthTech, w.X, email, signer)).StatusCode);
        Assert.Equal(0L, await InvitationsAsync(w.X.Org, email));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, w.X.Org, WarningAtGrant));
    }

    [Fact] // FX16-43-AC3 (replay, red first: the warning row is new): the invitation replayed with its operation id: one person, one invitation, one warning row (the replay answers the first result or refuses the existing email; never a second invitation)
    public async Task FX16_43_AC3_GivenInvite_WhenReplayed_ThenOneInvitationOneRow()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-iw3");
        var signer = await RoleAsync(w.X);
        Now = Day16(9);
        var email = Email(w.X, "rita");
        var op = Guid.NewGuid().ToString();

        await R9Calc.OkAsync(await InviteAsync(w.X.AdminA, w.X, email, signer, op), "invite");
        var replay = await InviteAsync(w.X.AdminA, w.X, email, signer, op);
        Assert.True(replay.IsSuccessStatusCode || (int)replay.StatusCode is 409 or 422, $"the replay: {(int)replay.StatusCode} {await replay.Content.ReadAsStringAsync()}");

        Assert.Equal(1L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.app_user WHERE email = @e", ("e", email)));
        Assert.Equal(1L, await InvitationsAsync(w.X.Org, email));
        Assert.Equal(1L, await WarnRowsAsync(fx, w.X.Org, await UserIdAsync(w.X.Org, email)));
    }

    [Fact] // FX16-43-AC3 (users import, red first): a users import row inviting a person with Signer on all sites, committed: one invited person and one warning_at_grant row for that person; a second commit of the same batch is refused and writes nothing
    public async Task FX16_43_AC3_GivenImportRowWithSigningRole_WhenCommitted_ThenOneWarningRow()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-iw3i");
        var signer = await RoleAsync(w.X);
        var roleName = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.role WHERE id = @r", ("r", signer)));
        await Run7.R3Onb.MailOnAsync(w.X.AdminA);
        Now = Day16(9);
        var tag = R9Calc.Hex(8);
        var email = $"imp.{tag}@people.r16.test";
        var csv = Run7.R3Onb.Csv(Run7.R3Onb.UsersHeader, $"U1-{tag},Ines Import,{email},,{roleName},yes,,");

        var upload = await R5Imports.UploadAsync(w.X.AdminA, "users", csv, "people.csv");
        var uploadText = await upload.Content.ReadAsStringAsync();
        Assert.True(upload.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"users upload: {(int)upload.StatusCode} {uploadText}");
        var batch = R5Imports.Id((JsonNode.Parse(uploadText) as JsonObject)!);
        var commit = await R5Imports.RunAsync(w.X.AdminA, batch, "commit");
        Assert.True(commit.IsSuccessStatusCode, $"commit: {(int)commit.StatusCode} {await commit.Content.ReadAsStringAsync()}");

        var ines = await UserIdAsync(w.X.Org, email);
        Assert.Equal(1L, await InvitationsAsync(w.X.Org, email));
        Assert.Equal(1L, await WarnRowsAsync(fx, w.X.Org, ines));

        var again = await R5Imports.RunAsync(w.X.AdminA, batch, "commit");
        Assert.True((int)again.StatusCode < 500, $"a second commit of the same batch is answered, not a server error: {(int)again.StatusCode}");
        Assert.Equal(1L, await InvitationsAsync(w.X.Org, email));
        Assert.Equal(1L, await WarnRowsAsync(fx, w.X.Org, ines));
    }
}
