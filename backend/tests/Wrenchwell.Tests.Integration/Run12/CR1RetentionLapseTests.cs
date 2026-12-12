using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 self-close review round 1 (QA31, red first; head 280d968f): code_review_r1_280d968f.json findings 3 and 7 under the Developer
/// dispositions CR1-3 and CR1-7 (F1061 kept). Re-read on disk at the head: RetentionService.ProposeAsync calls LapseStaleAsync (:306) in the
/// request's unit of work and may then throw 409 retention_acknowledgment_required (:310-311); TenantScopeMiddleware (Pipeline.cs:170-179) rolls
/// the unit back on any exception that reaches it (ProblemMiddleware sits outside it, Program.cs:32/40), so the withdrawal and its
/// records.retentionfloor.lapsed row are lost; LapseStaleAsync's cutoff is clock.UtcNow - 30 days (:452), the host clock. QA contract (each lives
/// here once; the Developer honours it or raises it):
/// R3a. (red, CR1-3) Hal (retention.acknowledge_floor on all sites) acknowledges 6 months; its acknowledged_at is set 31 days back by the database
///      clock. Alex (no verb) proposes 6 months with a reason: 409 retention_acknowledgment_required, no proposal - AND the acknowledgment is
///      withdrawn with exactly one records.retentionfloor.lapsed row naming it, read immediately after the 409 (no later call that could lapse it).
/// R3b. (guard, sibling: the acknowledge route) the same stale acknowledgment, then Hal acknowledges again: 201, the old one withdrawn with
///      exactly one lapsed row, the new one pending (the route that commits keeps its lapse).
/// R3c. (guard, cross-org) Bravo's administrator proposing for Alpha's type is refused; Alpha's stale acknowledgment stays pending with no
///      lapsed row (no lapse across organizations).
/// R7a. (red, CR1-7) the lapse cutoff is the database clock: acknowledged_at 29 days back by the database clock while the API clock (IClock) runs 2
///      days ahead; Hal acknowledges again: the old acknowledgment is NOT lapsed (still pending, no lapsed row) and the second acknowledgment is
///      409 (one pending per type) - today the host clock lapses it a day early and the second is 201.
/// R7b. (guard, sibling) acknowledged_at 31 days back with the API clock in step: lapsed (as R3b; the 30-day rule itself is kept).
/// The host clock cannot be set behind the database here (role assignments take effect from their real creation time, R12PermitR2c N1), so
/// the skew is pinned in the "host ahead" direction only (the reviewer's scenario). Structural twin: Run12RoundCR1Tests (no clock.UtcNow in the
/// lapse). Worlds: R12Prc.NowWorldAsync (fixture permit pack, cse_entry floor 12 months; IClock = database clock + 30 minutes). Synthetic data.
/// </summary>
public sealed class CR1RetentionLapseTests(TestDatabase fx)
{
    private const string Lapsed = "records.retentionfloor.lapsed";

    private sealed record H(R12Prm.World W, Guid Type, R2Pack.Person Hal);

    private async Task<H> HolderWorldAsync(string key)
    {
        var w = await R12Prc.NowWorldAsync(fx, key);
        var type = await R6Ret.PermitTypeIdAsync(fx, w.Pack, R12Prm.Cse);
        var hal = await R2Pack.PersonAsync(fx, w.X, await R4P.RoleAsync(w.X, ["records.view", "retention.acknowledge_floor"]), "Hal"); // all sites
        return new H(w, type, hal);
    }

    private async Task<Guid> AcknowledgedDaysAgoAsync(H h, int days)
    {
        var ack = R9Calc.Id(await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(h.Hal.Client, h.Type, 6, "month"), "Hal acknowledges 6 months"));
        await fx.SuperExecWithoutTriggersAsync("UPDATE rules.retention_acknowledgment SET acknowledged_at = clock_timestamp() - make_interval(days => @d) WHERE id = @a",
            ("d", days), ("a", ack));
        return ack;
    }

    private Task<string> AckStatusAsync(Guid org, Guid ack) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM rules.retention_acknowledgment WHERE id = @a", ("a", ack)));

    private Task<long> LapsedRowsAsync(Guid org, Guid ack) => R9Calc.AuditAsync(fx, org, Lapsed, ack);

    // ================================================================================= CR1-3 (the lapse survives the 409)

    [Fact] // R3a (red, CR1-3): a 31-day-old acknowledgment lapses even when Alex's proposal then answers 409: withdrawn + one lapsed row right after the 409 (today rolled back: pending, no row)
    public async Task CR1_3_GivenStaleAcknowledgment_WhenProposalRefused409_ThenLapseCommittedWithAuditRow()
    {
        var h = await HolderWorldAsync("cr13a");
        var ack = await AcknowledgedDaysAgoAsync(h, 31);
        var proposals = await R6Ret.ProposalAuditsAsync(fx, h.W.X.Org);
        await R9Calc.RefusedAsync(await R2Pack.ProposeAsync(h.W.X.AdminA, R2Pack.ProposalBody(h.Type, 6, "month", ackReason: R6Ret.ArchiveReason)), 409,
            R6Ret.AckRequired, R6Ret.AckRequiredText, "R3a: Alex proposes 31 days after Hal's acknowledgment");
        Assert.Equal(proposals, await R6Ret.ProposalAuditsAsync(fx, h.W.X.Org));
        Assert.True(await AckStatusAsync(h.W.X.Org, ack) == "withdrawn", "R3a: the stale acknowledgment is lapsed (withdrawn) although the proposal answered 409 (CR1-3)");
        Assert.Equal(1L, await LapsedRowsAsync(h.W.X.Org, ack));
    }

    [Fact] // R3b (guard, sibling: the acknowledge route): Hal acknowledges again after 31 days: 201, the old one withdrawn with one lapsed row, the new one pending
    public async Task CR1_3_Sibling_GivenStaleAcknowledgment_WhenHolderAcknowledgesAgain_ThenLapsedOnce()
    {
        var h = await HolderWorldAsync("cr13b");
        var ack = await AcknowledgedDaysAgoAsync(h, 31);
        var again = await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(h.Hal.Client, h.Type, 6, "month"), "R3b: Hal acknowledges again");
        Assert.Equal("pending", (string?)again["status"]);
        Assert.Equal("withdrawn", await AckStatusAsync(h.W.X.Org, ack));
        Assert.Equal(1L, await LapsedRowsAsync(h.W.X.Org, ack));
    }

    [Fact] // R3c (guard, cross-org): Bravo proposing for Alpha's type is refused; Alpha's stale acknowledgment stays pending with no lapsed row
    public async Task CR1_3_CrossOrg_GivenBravoProposes_ThenAlphaAcknowledgmentUntouched()
    {
        var h = await HolderWorldAsync("cr13x");
        var ack = await AcknowledgedDaysAgoAsync(h, 31);
        var bravo = await R12R6.BravoAsync(fx, "cr13x");
        var res = await R2Pack.ProposeAsync(bravo.AdminA, R2Pack.ProposalBody(h.Type, 6, "month", ackReason: R6Ret.ArchiveReason));
        Assert.False(res.IsSuccessStatusCode, $"R3c: Bravo's proposal of the Alpha-only pack type is refused: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("pending", await AckStatusAsync(h.W.X.Org, ack));
        Assert.Equal(0L, await LapsedRowsAsync(h.W.X.Org, ack));
    }

    // ================================================================================= CR1-7 (the lapse cutoff is the database clock)

    [Fact] // R7a (red, CR1-7): 29 days old by the database clock, API clock 2 days ahead: not lapsed, the second acknowledgment is 409 (today lapsed a day early, 201)
    public async Task CR1_7_GivenHostClockAhead_WhenAcknowledgment29DaysOldByDatabase_ThenNotLapsed()
    {
        var h = await HolderWorldAsync("cr17a");
        var ack = await AcknowledgedDaysAgoAsync(h, 29);
        Now = Now.AddDays(2); // the API host runs two days ahead of the database
        var res = await R6Ret.AcknowledgeAsync(h.Hal.Client, h.Type, 6, "month");
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(await AckStatusAsync(h.W.X.Org, ack) == "pending",
            $"R7a: an acknowledgment 29 days old by the database clock is not lapsed by a host clock 2 days ahead (CR1-7); second acknowledgment answered {(int)res.StatusCode} {body}");
        Assert.Equal(0L, await LapsedRowsAsync(h.W.X.Org, ack));
        Assert.True(res.StatusCode == HttpStatusCode.Conflict, $"R7a: one pending acknowledgment per type - the second is 409: {(int)res.StatusCode} {body}");
    }

    [Fact] // R7b (guard, sibling): 31 days old by the database clock with the API clock in step: lapsed, the new acknowledgment 201
    public async Task CR1_7_Sibling_GivenClocksInStep_WhenAcknowledgment31DaysOld_ThenLapsed()
    {
        var h = await HolderWorldAsync("cr17b");
        var ack = await AcknowledgedDaysAgoAsync(h, 31);
        await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(h.Hal.Client, h.Type, 6, "month"), "R7b: Hal acknowledges again");
        Assert.Equal("withdrawn", await AckStatusAsync(h.W.X.Org, ack));
        Assert.Equal(1L, await LapsedRowsAsync(h.W.X.Org, ack));
    }
}
