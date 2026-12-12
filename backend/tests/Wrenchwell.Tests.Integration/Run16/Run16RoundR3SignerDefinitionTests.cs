using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R3, FX16-10 (Run 15 final review C3; ruling RS-R16-10, Q1 accepted conservative; spec R3 4.9): one signer definition for the
/// two-administrator credential reset rule. SigningHolders.IsSignerAsync = IsHolderAsync (pack_records.sign, active sign-only accounts, slot
/// assignees) OR a member of SigningHoldersQuery.SignersAsync (pack_records.sign OR work_orders.sign). The reset rule at create uses it, so a
/// person holding only work_orders.sign (an operator; the baseline Technician holds work_orders.sign) is a signer: the request is pending,
/// another administrator is notified and decides. A person with no signing permission is still reset at once. The attestation guard keeps RC2
/// (pack_records.sign only, not tested here). The "one definition across the three consumers" part of AC3 is the structural pin in
/// Run16RoundR3Tests (reset rule + credential check + access review). Red first: AC1 and the Technician case are applied at once today.
/// </summary>
public sealed class Run16RoundR3SignerDefinitionTests(TestDatabase fx)
{
    private static string St(JsonObject o) => R9Calc.S(o, "status") ?? string.Empty;

    /// <summary>A person at South holding a custom role with exactly <paramref name="permissions"/> (no pack_records verb).</summary>
    private async Task<Guid> PersonWithAsync(R9Calc.Ctx x, string who, params string[] permissions)
    {
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, who + " role", permissions);
        return await fx.CreateUserWithRoleAsync(x.Org, $"{who} {Hex(4)}", $"{who.ToLowerInvariant().Replace(' ', '.')}.{Hex(8)}@{x.O.Org.Code}.test", role, [x.South]);
    }

    [Fact] // FX16-10-AC1 (red first: applied at once today): Rhea requests a second_factor_reset for operator Lena Park (work_orders.view and work_orders.sign, no pack_records.sign): target_is_signer true, pending, Omar notified, Rhea cannot approve her own request (409 second_administrator_required)
    public async Task FX16_10_AC1_GivenWorkOrderSignOnly_WhenResetRequested_ThenSignerAndPending()
    {
        var w = await Part11Async(fx, "r16-r3-sd1");
        var lena = await PersonWithAsync(w.X, "Lena Park", "work_orders.view", "work_orders.sign");
        Now = Day16(9);
        var omarNotices = await NoticesLikeAsync(fx, w.X.Org, "credential", w.X.O.Admin2Id);
        var made = await RequestOkAsync(w.X.AdminA, lena, SecondFactorReset);
        var id = R9Calc.Id(made);
        Assert.Equal("pending", St(made));
        var row = await ReqRowAsync(fx, w.X.Org, id);
        Assert.Equal("pending", R9Calc.S(row, "status"));
        Assert.Equal("true", R9Calc.S(row, "target_is_signer"));
        Assert.Equal(0L, await ReqAuditAsync(fx, w.X.Org, ReqApplied, id));
        Assert.True(await NoticesLikeAsync(fx, w.X.Org, "credential", w.X.O.Admin2Id) > omarNotices, "Omar (approver pool) is notified");
        await R9Calc.RefusedAsync(await ApproveReqAsync(w.X.AdminA, id), 409, SecondAdminRequired, null, "Rhea approves her own request");
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
    }

    [Fact] // FX16-10-AC1 (baseline Technician, red first): Sol South (baseline Technician: holds work_orders.sign) is a signer for the reset rule: a password_recall by one administrator is pending, not applied; Omar approves: applied
    public async Task FX16_10_AC1_GivenBaselineTechnician_WhenResetRequested_ThenPendingUntilSecondAdministrator()
    {
        var w = await Part11Async(fx, "r16-r3-sd1t");
        var sol = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.app_user WHERE full_name = 'Sol South'"));
        Now = Day16(9);
        var made = await RequestOkAsync(w.X.AdminA, sol, PasswordRecall);
        var id = R9Calc.Id(made);
        Assert.Equal("pending", St(made));
        Assert.Equal("true", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "target_is_signer"));
        Assert.False(await MustChangeOfAsync(fx, w.X.Org, sol), "nothing applied by one administrator");
        Assert.Equal("applied", St(await R9Calc.OkAsync(await ApproveReqAsync(w.X.AdminB, id), "Omar approves")));
        Assert.Equal("false", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "single_administrator"));
    }

    [Fact] // FX16-10-AC1 (sole administrator, PD12 unchanged): the operator's reset by the only administrator is applied alone and flagged single_administrator true
    public async Task FX16_10_AC1_GivenSoleAdministrator_WhenOperatorReset_ThenAppliedAndFlagged()
    {
        var w = await Part11Async(fx, "r16-r3-sd1s");
        var lena = await PersonWithAsync(w.X, "Lena Park", "work_orders.view", "work_orders.sign");
        await SoleAdminAsync(fx, w.X);
        Now = Day16(9);
        var made = await RequestOkAsync(w.X.AdminA, lena, SecondFactorReset);
        Assert.Equal("applied", St(made));
        var row = await ReqRowAsync(fx, w.X.Org, R9Calc.Id(made));
        Assert.Equal("true", R9Calc.S(row, "target_is_signer"));
        Assert.Equal("true", R9Calc.S(row, "single_administrator"));
    }

    [Fact] // FX16-10-AC2 (control, pin): Pablo Ruiz with only work_orders.view is reset at once by one administrator: target_is_signer false, applied, one applied row
    public async Task FX16_10_AC2_GivenNoSigningPermission_WhenResetRequested_ThenAppliedAtOnce()
    {
        var w = await Part11Async(fx, "r16-r3-sd2");
        var pablo = await PersonWithAsync(w.X, "Pablo Ruiz", "work_orders.view");
        Now = Day16(9);
        var made = await RequestOkAsync(w.X.AdminA, pablo, SecondFactorReset);
        var id = R9Calc.Id(made);
        Assert.Equal("applied", St(made));
        var row = await ReqRowAsync(fx, w.X.Org, id);
        Assert.Equal("false", R9Calc.S(row, "target_is_signer"));
        Assert.Equal("false", R9Calc.S(row, "single_administrator"));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, ReqApplied, id));
    }

    [Fact] // FX16-10-AC4 (isolation with a control): Bravo's operator with the same permissions: Bravo's request about her is pending and never notifies Alpha's administrators; Nadia (Bravo) targeting Alpha's Lena is 404 with no row in either organization; Alpha's Lena still reads signer
    public async Task FX16_10_AC4_GivenBravoOperator_WhenRulesRun_ThenNoCrossOrgAndAlphaStillSigner()
    {
        var a = await Part11Async(fx, "r16-r3-sd4");
        var b = await Part11Async(fx, "r16-r3-sd4b");
        var lena = await PersonWithAsync(a.X, "Lena Park", "work_orders.view", "work_orders.sign");
        var bravoOperator = await PersonWithAsync(b.X, "Lena Park", "work_orders.view", "work_orders.sign");
        Now = Day16(9);
        var alphaNotices = await NoticesLikeAsync(fx, a.X.Org, "credential", a.X.O.Admin2Id) + await NoticesLikeAsync(fx, a.X.Org, "credential", a.X.AdminAId);

        var bravoReq = await RequestOkAsync(b.X.AdminA, bravoOperator, SecondFactorReset, "Bravo request");
        Assert.Equal("pending", St(bravoReq));
        Assert.Equal(alphaNotices, await NoticesLikeAsync(fx, a.X.Org, "credential", a.X.O.Admin2Id) + await NoticesLikeAsync(fx, a.X.Org, "credential", a.X.AdminAId));

        await R15.NotFoundAsync(await RequestAsync(b.X.AdminA, lena, SecondFactorReset), "Nadia targets Alpha's Lena");
        Assert.Equal(0L, await ReqRowsAsync(fx, a.X.Org, lena));
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.credential_reset_request WHERE target_user_id = @t", ("t", lena)));

        var alpha = await RequestOkAsync(a.X.AdminA, lena, SecondFactorReset, "Alpha control");
        Assert.Equal("pending", St(alpha));
        Assert.Equal("true", R9Calc.S(await ReqRowAsync(fx, a.X.Org, R9Calc.Id(alpha)), "target_is_signer"));
    }
}
