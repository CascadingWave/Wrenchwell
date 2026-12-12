using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run16.R5Id;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-40 (R3 owed note, ruling RS-R5-3): when an applied credential request targets a signer (target_is_signer), the holders of the
/// organization's security contact role get a copy of credential.recalled (same name, kind and by; no link, no secret), through the new
/// INotifier.NotifySecurityContactsAsync (dedupe credential.recalled.sc:{requestId}); the person is still told; administrators who are not contacts get
/// nothing; a contact who is also the target gets ONE notice; no contact named: no copy, no error. Today only the person is told
/// (Run15R2Identity.R3EffectsAsync). World: R15c.WorldAsync (signers Dana and Rosalie, administrator A requests, administrator B approves).
/// Red first: AC1, AC1 (target is a contact) and AC3 replay; AC2 and the tenant case are pins.
/// </summary>
public sealed class Run16RoundR5SecurityContactCopyTests(TestDatabase fx)
{
    private async Task<Guid> ApplyRecallAsync(R15c.W w, Guid target, string? op = null)
    {
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, target, PasswordRecall));
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        await R9Calc.OkAsync(await ApproveReqAsync(w.X.AdminB, id, op), "the second administrator approves the recall");
        return id;
    }

    [Fact] // FX16-40-AC1 (red first): Sam holds the security contact role; signer Rosalie's password recall is applied by two administrators: Rosalie gets credential.recalled, Sam gets exactly one copy naming Rosalie; two notices in total; neither administrator gets one
    public async Task FX16_40_AC1_GivenSignerTargetAndContact_WhenRecallApplied_ThenPersonAndContactTold()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-sc1");
        var role = await ContactRoleAsync(w.X);
        var sam = await ContactPersonAsync(fx, w.X, role);
        Now = Day16(9);
        var before = await RecalledAllAsync(fx, w.X.Org);

        var id = await ApplyRecallAsync(w, w.Rosalie.Id);

        Assert.Equal("true", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "target_is_signer"));
        Assert.Equal(1L, await RecalledToAsync(fx, w.X.Org, w.Rosalie.Id));
        Assert.Equal(1L, await RecalledToAsync(fx, w.X.Org, sam));
        Assert.Equal(before + 2, await RecalledAllAsync(fx, w.X.Org));
        Assert.Equal(0L, await RecalledToAsync(fx, w.X.Org, w.X.AdminAId));
        Assert.Equal(0L, await RecalledToAsync(fx, w.X.Org, w.X.O.Admin2Id));
        var copy = await RecalledTextAsync(fx, w.X.Org, sam);
        Assert.Contains(w.Rosalie.Name, copy, StringComparison.Ordinal);
        Assert.DoesNotContain("password-reset", copy, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", copy, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FX16-40-AC1 (red first: one notice per person): the target Rosalie also holds the security contact role: she gets ONE credential.recalled, Sam one; never two to the same person
    public async Task FX16_40_AC1_GivenTargetIsAlsoContact_WhenRecallApplied_ThenOneNoticeEach()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-sc1t");
        var role = await ContactRoleAsync(w.X);
        var sam = await ContactPersonAsync(fx, w.X, role);
        await R9Calc.OkAsync(await AssignRawAsync(w.X.AdminA, w.Rosalie.Id, role, w.X.South), "Rosalie also holds the security contact role");
        Now = Day16(9);

        await ApplyRecallAsync(w, w.Rosalie.Id);

        Assert.Equal(1L, await RecalledToAsync(fx, w.X.Org, w.Rosalie.Id));
        Assert.Equal(1L, await RecalledToAsync(fx, w.X.Org, sam));
    }

    [Fact] // FX16-40-AC2 (pin): a non-signer target (Read-only/Auditor, applied at once by one administrator) with Sam as contact: only the person is told, no copy
    public async Task FX16_40_AC2_GivenNonSignerTarget_WhenApplied_ThenOnlyPersonTold()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-sc2");
        var role = await ContactRoleAsync(w.X);
        var sam = await ContactPersonAsync(fx, w.X, role);
        var rory = await fx.CreateUserAsync(w.X.Org, "Rory Readonly", $"rory.{Guid.NewGuid():N}@r16.test", BaselineRoles.Auditor, [w.X.South]);
        Now = Day16(9);

        var made = await RequestOkAsync(w.X.AdminA, rory, SecondFactorReset);
        Assert.Equal("applied", R9Calc.S(made, "status"));
        Assert.Equal("false", R9Calc.S(await ReqRowAsync(fx, w.X.Org, R9Calc.Id(made)), "target_is_signer"));
        Assert.Equal(1L, await RecalledToAsync(fx, w.X.Org, rory));
        Assert.Equal(0L, await RecalledToAsync(fx, w.X.Org, sam));
    }

    [Fact] // FX16-40-AC2 (pin): a signer target with no security contact named: the apply succeeds and only the person is told (no error, no copy)
    public async Task FX16_40_AC2_GivenSignerTargetAndNoContact_WhenApplied_ThenOnlyPersonToldNoError()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-sc2n");
        Now = Day16(9);
        var before = await RecalledAllAsync(fx, w.X.Org);

        var id = await ApplyRecallAsync(w, w.Rosalie.Id);

        Assert.Equal("applied", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        Assert.Equal(1L, await RecalledToAsync(fx, w.X.Org, w.Rosalie.Id));
        Assert.Equal(before + 1, await RecalledAllAsync(fx, w.X.Org));
    }

    [Fact] // FX16-40-AC3 (replay, red first: Sam's one copy is the new behaviour): the approval replayed with its operation id answers the first result; Rosalie and Sam each still have exactly one notice; one applied row
    public async Task FX16_40_AC3_GivenAppliedRecall_WhenApprovalReplayed_ThenNoSecondCopy()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-sc3");
        var role = await ContactRoleAsync(w.X);
        var sam = await ContactPersonAsync(fx, w.X, role);
        Now = Day16(9);
        var op = Guid.NewGuid().ToString();
        var id = await ApplyRecallAsync(w, w.Rosalie.Id, op);

        var replay = await ApproveReqAsync(w.X.AdminB, id, op);
        Assert.True(replay.IsSuccessStatusCode || (int)replay.StatusCode == 409, $"the replay answers the first result (or not pending): {(int)replay.StatusCode} {await replay.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await RecalledToAsync(fx, w.X.Org, w.Rosalie.Id));
        Assert.Equal(1L, await RecalledToAsync(fx, w.X.Org, sam));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, ReqApplied, id));
    }

    [Fact] // FX16-40-AC3 (tenant, with a control): Bravo names its own contact Bea; Alpha's signer recall is applied: Alpha's contact gets the copy (control), Bea gets nothing; Bravo's administrator cannot approve Alpha's request (404)
    public async Task FX16_40_AC3_GivenBravoContact_WhenAlphaRecallApplied_ThenBravoToldNothing()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-sc3t");
        var b = await R15c.WorldAsync(fx, "r16-r5-sc3tb");
        var sam = await ContactPersonAsync(fx, w.X, await ContactRoleAsync(w.X));
        var bea = await ContactPersonAsync(fx, b.X, await ContactRoleAsync(b.X), "Bea");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Rosalie.Id, PasswordRecall));
        Assert.Equal(HttpStatusCode.NotFound, (await ApproveReqAsync(b.X.AdminA, id)).StatusCode);
        await R9Calc.OkAsync(await ApproveReqAsync(w.X.AdminB, id), "Alpha's second administrator approves");

        Assert.Equal(1L, await RecalledToAsync(fx, w.X.Org, sam));
        Assert.Equal(0L, await RecalledAllAsync(fx, b.X.Org));
        Assert.Equal(0L, await RecalledToAsync(fx, b.X.Org, bea));
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.notification WHERE recipient_user_id = @u AND dedupe_key LIKE 'credential.recalled%'", ("u", bea)));
    }
}
