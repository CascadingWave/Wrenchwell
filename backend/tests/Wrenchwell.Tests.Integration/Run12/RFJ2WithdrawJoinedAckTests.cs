using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster J item 2 (QA29, red first; head 0f57d467): work\fixitems_r6a.txt item 2 (MEDIUM Confirmed, retention
/// acknowledgment). RetentionService.WithdrawProposalAsync (533-545) withdraws only acknowledgments with ProposalId == the proposal, but a
/// JOINED holder acknowledgment keeps a null proposal_id and is linked through the proposal body's AcknowledgmentId (F913). After the withdraw
/// it stays pending: the holder's next acknowledgment hits the pending-unique index (409), and a later same-period proposal silently joins the
/// stale reason. QA contract (each lives here once; the Developer honours it or raises it):
/// J2a. Dana (holder) acknowledges 6 months; Alex (records.administer, no verb) proposes 6 months (joins); Alex withdraws: the acknowledgment
///      reads status withdrawn, and Dana's new acknowledgment of the same type answers 201 (pending).
/// J2b. After that withdraw, Alex proposing 6 months again (no new holder acknowledgment) is 409 retention_acknowledgment_required (the stale
///      reason is never joined) and writes no proposal.
/// J2c. (sibling, guard) two pending proposals joined to the same acknowledgment: withdrawing ONE keeps the acknowledgment pending (another
///      pending proposal still names it) and administrator B's approval of the other applies it.
/// J2d. Cross-organization: Bravo's administrator withdrawing Alpha's proposal is the unknown 404 and Alpha's acknowledgment stays pending.
/// R12Prc.NowWorldAsync world (permit fixture pack, cse_entry floor 12 months), as R6RetentionTests SAF-68. Synthetic data only.
/// </summary>
public sealed class RFJ2WithdrawJoinedAckTests(TestDatabase fx)
{
    private sealed record J(R12Prm.World W, R2Pack.Person Dana, Guid Type, Guid Ack, Guid Proposal);

    private async Task<J> JoinedAsync(string key)
    {
        var w = await R12Prc.NowWorldAsync(fx, key);
        var dana = await R6Ret.CoordinatorAsync(fx, w.X, "DanaOrtiz");
        var type = await R6Ret.PermitTypeIdAsync(fx, w.Pack, Cse);
        var ack = R9Calc.Id(await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(dana.Client, type, 6, "month"), "Dana acknowledges 6 months"));
        var proposal = await ProposeAsync(w, type);
        return new J(w, dana, type, ack, proposal);
    }

    private static async Task<Guid> ProposeAsync(R12Prm.World w, Guid type) =>
        R9Calc.Id(await R9Calc.OkAsync(await R2Pack.ProposeAsync(w.X.AdminA, R2Pack.ProposalBody(type, 6, "month", ackReason: R6Ret.ArchiveReason)), "Alex proposes 6 months (joins)"));

    private static Task<HttpResponseMessage> WithdrawAsync(ApiClient c, Guid proposal) =>
        R9Calc.OpPostAsync(c, $"{R2Pack.Proposals}/{proposal}/withdraw", new { reason = "Proposal withdrawn after review (QA29)" });

    private Task<string> AckStatusAsync(Guid org, Guid ack) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM rules.retention_acknowledgment WHERE id = @a", ("a", ack)));

    [Fact] // J2a (red): withdraw of the joined proposal -> the holder acknowledgment reads withdrawn and Dana's new acknowledgment is 201 (today: pending, and 409 on the pending-unique index)
    public async Task RFJ2_GivenJoinedProposal_WhenWithdrawn_ThenAcknowledgmentWithdrawnAndNewOneAccepted()
    {
        var j = await JoinedAsync("rfj2a");
        var res = await WithdrawAsync(j.W.X.AdminA, j.Proposal);
        Assert.True(res.IsSuccessStatusCode, $"Alex withdraws: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("withdrawn", await AckStatusAsync(j.W.X.Org, j.Ack));
        var again = await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(j.Dana.Client, j.Type, 6, "month"), "Dana acknowledges again after the withdraw");
        Assert.Equal("pending", (string?)again["status"]);
        Assert.NotEqual(j.Ack, R9Calc.Id(again));
    }

    [Fact] // J2b (red): after the withdraw Alex proposes 6 months again without a new holder acknowledgment -> 409 retention_acknowledgment_required, no proposal written (today 200: joins the stale acknowledgment)
    public async Task RFJ2_GivenWithdrawnJoinedProposal_WhenProposedAgain_ThenAcknowledgmentRequired()
    {
        var j = await JoinedAsync("rfj2b");
        Assert.True((await WithdrawAsync(j.W.X.AdminA, j.Proposal)).IsSuccessStatusCode, "Alex withdraws");
        var proposals = await R6Ret.ProposalAuditsAsync(fx, j.W.X.Org);
        await R9Calc.RefusedAsync(await R2Pack.ProposeAsync(j.W.X.AdminA, R2Pack.ProposalBody(j.Type, 6, "month", ackReason: R6Ret.ArchiveReason)), 409, R6Ret.AckRequired,
            R6Ret.AckRequiredText, "Alex proposes again after the withdraw");
        Assert.Equal(proposals, await R6Ret.ProposalAuditsAsync(fx, j.W.X.Org));
    }

    [Fact] // J2c sibling (guard): two pending proposals joined to Dana's acknowledgment; withdrawing the first keeps it pending, Bea's approval of the second applies it
    public async Task RFJ2_Sibling_GivenTwoJoinedProposals_WhenOneWithdrawn_ThenAcknowledgmentKeptAndApplied()
    {
        var j = await JoinedAsync("rfj2s");
        var second = await ProposeAsync(j.W, j.Type);
        Assert.True((await WithdrawAsync(j.W.X.AdminA, j.Proposal)).IsSuccessStatusCode, "Alex withdraws the first");
        Assert.Equal("pending", await AckStatusAsync(j.W.X.Org, j.Ack));
        await R9Calc.OkAsync(await R2Pack.ApproveProposalAsync(j.W.X.AdminB, second), "Bea approves the second");
        Assert.Equal("applied", await AckStatusAsync(j.W.X.Org, j.Ack));
    }

    [Fact] // J2d cross-org (guard): Bravo's administrator withdraws Alpha's proposal -> 404; Alpha's acknowledgment and proposal stay pending
    public async Task RFJ2_CrossOrg_GivenBravo_WhenWithdrawsAlphaProposal_Then404AndPending()
    {
        var j = await JoinedAsync("rfj2x");
        var bravo = await R12R6.BravoAsync(fx, "rfj2x");
        var unknown = await R12Rec.NotFoundAsync(await WithdrawAsync(bravo.AdminA, Guid.CreateVersion7()), "Bravo withdraws a random proposal");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await WithdrawAsync(bravo.AdminA, j.Proposal), "Bravo withdraws Alpha's proposal"));
        Assert.Equal("pending", await AckStatusAsync(j.W.X.Org, j.Ack));
        var listRes = await j.W.X.AdminA.GetAsync(R2Pack.Proposals);
        var list = await listRes.Content.ReadAsStringAsync();
        Assert.True(listRes.IsSuccessStatusCode, $"Alex lists proposals: {(int)listRes.StatusCode} {list}");
        Assert.Contains(j.Proposal.ToString(), list, StringComparison.OrdinalIgnoreCase);
    }
}
