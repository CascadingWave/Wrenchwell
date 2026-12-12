using System.Net;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-37 (F1725 first half; CR2-4 pattern): ApproveAsync reads dbNow BEFORE LockedAsync (Run15R2Identity.cs ApproveAsync), so a
/// request that expires while the approval waits for the row lock (SELECT ... FOR UPDATE, a blocking lock, no NOWAIT) is never seen as expired and
/// is APPLIED today. The fix (as RejectAsync): a savepoint before the lock, the DB clock re-read after it; on ExpiresAt &lt;= that instant roll back
/// to the savepoint (releases the row lock), detach, ExpireIfDueAsync (own unit: status expired, no decider, one identity.credentialreset.expired
/// row) and answer 409 request_expired. World: R15b.Part11Async (administrator A requests, administrator B approves; signer Marcus is the target,
/// so the request waits for a second administrator). Red first: AC1 (today 200 applied). AC2 and AC3 are pins.
/// </summary>
public sealed class Run16RoundR5ApproveExpiryTests(TestDatabase fx)
{
    /// <summary>
    /// Holds the request's row lock from a second connection, moves expires_at to the DB clock + 6 s, starts the approval, waits until it blocks on
    /// the lock (pg_stat_activity), checks the first expiry check passed (still unexpired), waits past expires_at, releases. Returns the response.
    /// </summary>
    private async Task<HttpResponseMessage> ApproveAcrossExpiryAsync(ApiClient approver, Guid id, string? op = null)
    {
        await using var holder = await fx.OpenAsync(DbRole.Super);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.credential_reset_request SET expires_at = clock_timestamp() + interval '6 seconds' WHERE id = @i", ("i", id));
        await Sql.ExecAsync(holder, "BEGIN");
        await Sql.ExecAsync(holder, "SELECT 1 FROM app.credential_reset_request WHERE id = @i FOR UPDATE", ("i", id));
        var approve = ApproveReqAsync(approver, id, op);
        try
        {
            await using var probe = await fx.OpenAsync(DbRole.Super);
            var waiting = false;
            for (var i = 0; i < 100 && !waiting && !approve.IsCompleted; i++)
            {
                waiting = await Sql.ScalarAsync<long>(probe, """
                    SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND query ILIKE '%credential_reset_request%FOR UPDATE%'
                    """) > 0;
                if (!waiting) await Task.Delay(50);
            }

            Assert.True(waiting, "the approval waits for the row lock");
            Assert.True(await Sql.ScalarAsync<bool>(probe, "SELECT expires_at > clock_timestamp() FROM app.credential_reset_request WHERE id = @i", ("i", id)),
                "the approval passed its first expiry check before the request expired (the post-lock check is the one exercised)");
            for (var i = 0; i < 200 && await Sql.ScalarAsync<bool>(probe, "SELECT expires_at > clock_timestamp() FROM app.credential_reset_request WHERE id = @i", ("i", id)); i++)
                await Task.Delay(50);
        }
        finally
        {
            await Sql.ExecAsync(holder, "ROLLBACK");
        }

        return await approve;
    }

    [Fact] // FX16-37-AC1 (red first: today the approval applies the expired request): the request expires while Lee's approval waits for the row lock: 409 request_expired, the row reads expired with no decider and no applied_at, exactly one expired row, no approved or applied row, Marcus's factors and sessions untouched
    public async Task FX16_37_AC1_GivenRequestExpiresWhileApprovalWaitsForLock_WhenApproved_Then409AndExpired()
    {
        var w = await Part11Async(fx, "r16-r5-ae1");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset));
        await ApproveReqAsync(w.X.AdminB, Guid.CreateVersion7()); // warm the approval path, so the first check below runs well inside the expiry window
        var factors = await ActiveFactorsAsync(fx, w.X.Org, w.Marcus.Id);
        var sessions = await LiveSessionsAsync(fx, w.X.Org, w.Marcus.Id);
        Assert.True(factors >= 1, "Marcus has an active factor before the approval");

        var res = await ApproveAcrossExpiryAsync(w.X.AdminB, id);

        await R9Calc.RefusedAsync(res, 409, Expired, null, "approval after the request expired under the lock");
        var row = await ReqRowAsync(fx, w.X.Org, id);
        Assert.Equal("expired", R9Calc.S(row, "status"));
        Assert.Null(R9Calc.S(row, "decided_by"));
        Assert.Null(R9Calc.S(row, "applied_at"));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, CredentialRequestEvents.Expired, id));
        Assert.Equal(0L, await ReqAuditAsync(fx, w.X.Org, ReqApproved, id));
        Assert.Equal(0L, await ReqAuditAsync(fx, w.X.Org, ReqApplied, id));
        Assert.Equal(factors, await ActiveFactorsAsync(fx, w.X.Org, w.Marcus.Id));
        Assert.Equal(sessions, await LiveSessionsAsync(fx, w.X.Org, w.Marcus.Id));
    }

    [Fact] // FX16-37-AC1 (password recall, red first): the same lock-wait expiry on a password_recall: 409 request_expired, expired, must_change NOT set, no reset issued, sessions untouched
    public async Task FX16_37_AC1_GivenRecallExpiresWhileApprovalWaitsForLock_WhenApproved_ThenPasswordUntouched()
    {
        var w = await Part11Async(fx, "r16-r5-ae1p");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, PasswordRecall));
        await ApproveReqAsync(w.X.AdminB, Guid.CreateVersion7());
        var sessions = await LiveSessionsAsync(fx, w.X.Org, w.Marcus.Id);
        var resets = await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.password_reset_request WHERE user_id = @u", ("u", w.Marcus.Id));

        await R9Calc.RefusedAsync(await ApproveAcrossExpiryAsync(w.X.AdminB, id), 409, Expired, null, "recall approval after expiry under the lock");

        Assert.Equal("expired", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, CredentialRequestEvents.Expired, id));
        Assert.False(await MustChangeOfAsync(fx, w.X.Org, w.Marcus.Id), "the password is not recalled");
        Assert.Equal(resets, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.password_reset_request WHERE user_id = @u", ("u", w.Marcus.Id)));
        Assert.Equal(sessions, await LiveSessionsAsync(fx, w.X.Org, w.Marcus.Id));
    }

    [Fact] // FX16-37-AC2 (pin): the requester approves (409 second_administrator_required), the target approves a request about herself (403 target_approves), another administrator approves a valid request (200 applied, one applied row, no expired row)
    public async Task FX16_37_AC2_GivenRefusalsAndValidApproval_WhenApproved_ThenUnchanged()
    {
        var w = await Part11Async(fx, "r16-r5-ae2");
        Now = Day16(9);
        var aboutMarcus = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset));
        var aboutLee = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.X.O.Admin2Id, SecondFactorReset, "request about Lee"));
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, aboutLee), "status"));

        await R9Calc.RefusedAsync(await ApproveReqAsync(w.X.AdminA, aboutMarcus), 409, SecondAdminRequired, null, "the requester approves");
        await R9Calc.RefusedAsync(await ApproveReqAsync(w.X.AdminB, aboutLee), 403, "credential_target_cannot_decide", null, "the target approves");
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, aboutMarcus), "status"));
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, aboutLee), "status"));

        Now = Day16(9, 30);
        Assert.Equal("applied", R9Calc.S(await R9Calc.OkAsync(await ApproveReqAsync(w.X.AdminB, aboutMarcus), "Lee approves"), "status"));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, ReqApplied, aboutMarcus));
        Assert.Equal(0L, await ReqAuditAsync(fx, w.X.Org, CredentialRequestEvents.Expired, aboutMarcus));
        Assert.Equal(0L, await ActiveFactorsAsync(fx, w.X.Org, w.Marcus.Id));
    }

    [Fact] // FX16-37-AC3 (replay, red first): after the lock-wait expiry the approval is retried with the same operation id and with a new one: both 409 request_expired (or the stored first answer), the row stays expired, still exactly one expired row, nothing applied
    public async Task FX16_37_AC3_GivenExpiredUnderLock_WhenRetried_ThenStill409AndOneExpiredRow()
    {
        var w = await Part11Async(fx, "r16-r5-ae3");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset));
        await ApproveReqAsync(w.X.AdminB, Guid.CreateVersion7());
        var op = Guid.NewGuid().ToString();
        await R9Calc.RefusedAsync(await ApproveAcrossExpiryAsync(w.X.AdminB, id, op), 409, Expired, null, "the first approval");

        await R9Calc.RefusedAsync(await ApproveReqAsync(w.X.AdminB, id, op), 409, null, null, "the same operation replayed");
        var again = await ApproveReqAsync(w.X.AdminB, id);
        var body = await again.Content.ReadAsStringAsync();
        Assert.True((int)again.StatusCode == 409 && (body.Contains(Expired, StringComparison.Ordinal) || body.Contains(NotPending, StringComparison.Ordinal)),
            $"a new approval of the expired request: {(int)again.StatusCode} {body}");
        Assert.Equal("expired", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, CredentialRequestEvents.Expired, id));
        Assert.Equal(0L, await ReqAuditAsync(fx, w.X.Org, ReqApplied, id));
    }

    [Fact] // FX16-37-AC3 (isolation with a control): Nadia (Bravo administrator) approves Alpha's pending request id: the random-id 404 body, nothing written in Alpha; control: Lee (Alpha) approves it, 200
    public async Task FX16_37_AC3_GivenBravoAdministrator_WhenApprovingAlphaRequest_Then404AndControl()
    {
        var w = await Part11Async(fx, "r16-r5-ae3i");
        var b = await Part11Async(fx, "r16-r5-ae3ib");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset));
        var random = await R15.NotFoundAsync(await ApproveReqAsync(b.X.AdminA, Guid.CreateVersion7()), "random id");
        Assert.Equal(random, await R15.NotFoundAsync(await ApproveReqAsync(b.X.AdminA, id), "Nadia approves Alpha's request"));
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        Assert.Equal(0L, await ReqAuditAsync(fx, w.X.Org, ReqApproved, id));
        Assert.Equal(HttpStatusCode.OK, (await ApproveReqAsync(w.X.AdminB, id)).StatusCode);
    }
}
