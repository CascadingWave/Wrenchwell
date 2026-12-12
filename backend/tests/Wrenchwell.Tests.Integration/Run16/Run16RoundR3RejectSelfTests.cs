using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R3, FX16-1 (F1723, ruling RS-R16-1; spec R3 4.1): a credential request is decided by a person other than the requester. RejectAsync
/// refuses the requester AFTER the not-pending check and before any change: 409 credential_requester_cannot_reject, one
/// identity.credentialreset.refused row naming the request and that code (own unit, required), the request stays pending with no decider, no
/// rejected row. Withdraw (requester only) and approve/reject by another administrator are unchanged. The world is R15b.Part11Async
/// (administrator A = "Rhea" in the entry, administrator B = "Omar", signer Marcus = "Tessa": a signer target, so the request stays pending).
/// Red first: AC1 and AC3 fail today (the requester's reject succeeds); AC2 and AC4 are pins.
/// </summary>
public sealed class Run16RoundR3RejectSelfTests(TestDatabase fx)
{
    public const string RequesterRejects = "credential_requester_cannot_reject";

    /// <summary>Refusal rows about the request (entity id or payload) whose payload carries <paramref name="code"/>.</summary>
    private Task<long> RefusedWithCodeAsync(Guid org, Guid request, string code) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a AND (entity_id = @r OR new_value::text LIKE '%' || @t || '%')
            AND new_value::text LIKE '%' || @c || '%'
            """, ("a", ReqRefused), ("r", request), ("t", request.ToString()), ("c", code));

    [Fact] // FX16-1-AC1 (negative, red first: the reject succeeds today): Rhea made the pending second_factor_reset about Tessa and rejects it herself: 409 credential_requester_cannot_reject, still pending with no decider, one refused row with the code, no rejected row
    public async Task FX16_1_AC1_GivenRequesterRejects_WhenRejected_Then409AndStillPending()
    {
        var w = await Part11Async(fx, "r16-r3-rs1");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset));
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        var factors = await ActiveFactorsAsync(fx, w.X.Org, w.Marcus.Id);

        await R9Calc.RefusedAsync(await RejectReqAsync(w.X.AdminA, id, "Made by mistake"), 409, RequesterRejects, null, "the requester rejects her own request");

        var row = await ReqRowAsync(fx, w.X.Org, id);
        Assert.Equal("pending", R9Calc.S(row, "status"));
        Assert.Null(R9Calc.S(row, "decided_by"));
        Assert.Null(R9Calc.S(row, "decided_at"));
        Assert.Equal(1L, await RefusedWithCodeAsync(w.X.Org, id, RequesterRejects));
        Assert.Equal(0L, await ReqAuditAsync(fx, w.X.Org, ReqRejected, id));
        Assert.Equal(factors, await ActiveFactorsAsync(fx, w.X.Org, w.Marcus.Id));
    }

    [Fact] // FX16-1-AC1 (message): the refusal tells the requester to withdraw or ask another administrator
    public async Task FX16_1_AC1_GivenRequesterRejects_WhenRefused_ThenMessageNamesWithdraw()
    {
        var w = await Part11Async(fx, "r16-r3-rs1m");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, PasswordRecall));
        await R9Calc.RefusedAsync(await RejectReqAsync(w.X.AdminA, id, "Made by mistake"), 409, RequesterRejects,
            "You made this request. Withdraw it instead, or ask another administrator to decide.", "the requester rejects");
        Assert.False(await MustChangeOfAsync(fx, w.X.Org, w.Marcus.Id), "a refused reject changes nothing");
    }

    [Fact] // FX16-1-AC1 (order of checks): a request no longer pending answers request_not_pending to the requester too (the not-pending check comes first), with no requester refusal row
    public async Task FX16_1_AC1_GivenWithdrawnRequest_WhenRequesterRejects_ThenNotPendingFirst()
    {
        var w = await Part11Async(fx, "r16-r3-rs1o");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset));
        await R9Calc.OkAsync(await WithdrawReqAsync(w.X.AdminA, id), "Rhea withdraws");
        await R9Calc.RefusedAsync(await RejectReqAsync(w.X.AdminA, id, "Made by mistake"), 409, NotPending, null, "reject after withdraw");
        Assert.Equal(0L, await RefusedWithCodeAsync(w.X.Org, id, RequesterRejects));
        Assert.Equal("withdrawn", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
    }

    [Fact] // FX16-1-AC2 (control, pin): Rhea withdraws her request (withdrawn, one withdrawn row); on a second request Rhea makes, Omar rejects (rejected, Omar the decider); both three-segment events
    public async Task FX16_1_AC2_GivenRequester_WhenWithdrawsAndOtherRejects_ThenBothEnd()
    {
        var w = await Part11Async(fx, "r16-r3-rs2");
        Now = Day16(9);
        var first = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset));
        await R9Calc.OkAsync(await WithdrawReqAsync(w.X.AdminA, first, "Phone found again"), "Rhea withdraws");
        Assert.Equal("withdrawn", R9Calc.S(await ReqRowAsync(fx, w.X.Org, first), "status"));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, ReqWithdrawn, first));

        var second = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Dana.Id, PasswordRecall, "request about Dana"));
        await R9Calc.OkAsync(await RejectReqAsync(w.X.AdminB, second, "Not confirmed with the person"), "Omar rejects");
        var row = await ReqRowAsync(fx, w.X.Org, second);
        Assert.Equal("rejected", R9Calc.S(row, "status"));
        Assert.Equal(w.X.O.Admin2Id.ToString(), R9Calc.S(row, "decided_by"));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, ReqRejected, second));
        Assert.All(new[] { ReqWithdrawn, ReqRejected }, e => Assert.Equal(3, e.Split('.').Length));
    }

    [Fact] // FX16-1-AC3 (race and replay, red first): Rhea's reject sent twice at the same instant while Omar rejects: exactly one terminal state (Omar's reject), Rhea's two calls 409 (requester code or request_not_pending), at most one refused row per refused call, one rejected row
    public async Task FX16_1_AC3_GivenRequesterTwiceAndOther_WhenRacing_ThenOneRejectByOther()
    {
        var w = await Part11Async(fx, "r16-r3-rs3");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset));
        var results = await Task.WhenAll(
            RejectReqAsync(w.X.AdminA, id, "Made by mistake"),
            RejectReqAsync(w.X.AdminA, id, "Made by mistake"),
            RejectReqAsync(w.X.AdminB, id, "Not confirmed with the person"));
        var rhea = results.Take(2).ToArray();
        foreach (var r in rhea)
        {
            var body = await r.Content.ReadAsStringAsync();
            Assert.True((int)r.StatusCode == 409 && (body.Contains(RequesterRejects, StringComparison.Ordinal) || body.Contains(NotPending, StringComparison.Ordinal)),
                $"Rhea's reject is refused: {(int)r.StatusCode} {body}");
        }

        Assert.True(results[2].IsSuccessStatusCode, $"Omar rejects: {(int)results[2].StatusCode} {await results[2].Content.ReadAsStringAsync()}");
        var row = await ReqRowAsync(fx, w.X.Org, id);
        Assert.Equal("rejected", R9Calc.S(row, "status"));
        Assert.Equal(w.X.O.Admin2Id.ToString(), R9Calc.S(row, "decided_by"));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, ReqRejected, id));
        Assert.True(await RefusedWithCodeAsync(w.X.Org, id, RequesterRejects) <= 2, "at most one refused row per refused call");
    }

    [Fact] // FX16-1-AC4 (isolation with a control): Nadia (Bravo administrator) rejects and withdraws Alpha's request id: both the unknown-id 404 body, nothing written in Alpha; control: Omar (Alpha) rejects it, 200
    public async Task FX16_1_AC4_GivenBravoAdministrator_WhenRejectingAlphaRequest_Then404AndControl()
    {
        var w = await Part11Async(fx, "r16-r3-rs4");
        var b = await Part11Async(fx, "r16-r3-rs4b");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset));
        var refusedBefore = await RowsAsync(fx, w.X.Org, ReqRefused);
        var random = await R15.NotFoundAsync(await RejectReqAsync(b.X.AdminA, Guid.CreateVersion7()), "random id");
        Assert.Equal(random, await R15.NotFoundAsync(await RejectReqAsync(b.X.AdminA, id), "Nadia rejects"));
        Assert.Equal(random, await R15.NotFoundAsync(await WithdrawReqAsync(b.X.AdminA, id), "Nadia withdraws"));
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        Assert.Equal(refusedBefore, await RowsAsync(fx, w.X.Org, ReqRefused));
        Assert.Equal(0L, await ReqAuditAsync(fx, w.X.Org, ReqRejected, id));
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.credential_reset_request"));
        Assert.Equal(HttpStatusCode.OK, (await RejectReqAsync(w.X.AdminB, id)).StatusCode);
    }
}
