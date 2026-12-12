using System.Globalization;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 self-close review round 2 (QA32, red first; head 832b2ab0): code_review_r2_832b2ab0.json finding 3 under the Developer
/// disposition CR2-3 (nit; acknowledged_at stamped on the database clock). Re-read on disk at the head: RetentionService.AcknowledgeFloorAsync
/// stamps AcknowledgedAt = clock.UtcNow (RetentionService.cs:385) and ProposeAsync does the same for the acknowledgment it writes itself
/// (:321), while LapseStaleAsync compares acknowledged_at against a DbClock cutoff (:456, CR1-7): a host/database skew moves the 30-day lapse.
/// QA contract (each lives here once; the Developer honours it or raises it):
/// K3a. (red) Hal (records.view, retention.acknowledge_floor on all sites) acknowledges 6 months for the fixture permit type cse_entry while the
///      API clock (IClock) runs one hour ahead of the database: the stored acknowledged_at is the database clock (within 120 s of
///      clock_timestamp(), more than 5 minutes from the API clock) - today the API clock.
/// K3b. (red, sibling: the proposal path) Hap (records.view, records.administer, retention.acknowledge_floor on all sites) proposes 6 months with
///      an acknowledgment reason and no pending acknowledgment to join: the acknowledgment the proposal writes carries the database clock too.
/// K3c. (guard, cross-org) Bravo's administrator acknowledging for Alpha's type is refused and no acknowledgment row is written in Alpha.
/// The skew is the "host ahead" direction only (the host cannot be set behind: role assignments take effect from their real creation time,
/// R12PermitR2c N1). Worlds: R12Prc.NowWorldAsync (fixture permit pack, cse_entry floor 12 months). Synthetic data.
/// </summary>
public sealed class CR2AcknowledgedAtClockTests(TestDatabase fx)
{
    private sealed record H(R12Prm.World W, Guid Type);

    private async Task<H> WorldAsync(string key)
    {
        var w = await R12Prc.NowWorldAsync(fx, key);
        return new H(w, await R6Ret.PermitTypeIdAsync(fx, w.Pack, R12Prm.Cse));
    }

    private async Task<DateTimeOffset> AcknowledgedAtAsync(Guid org, string where, (string, object?) p)
    {
        var text = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT to_char(acknowledged_at AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"') FROM rules.retention_acknowledgment WHERE " + where, p));
        return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
    }

    [Fact] // K3a (red): the holder's acknowledgment is stamped on the database clock while the API clock runs an hour ahead (today the API clock)
    public async Task CR2_3_GivenHostClockAhead_WhenHolderAcknowledges_ThenAcknowledgedAtIsDatabaseClock()
    {
        var h = await WorldAsync("cr23a");
        var hal = await R2Pack.PersonAsync(fx, h.W.X, await R4P.RoleAsync(h.W.X, ["records.view", "retention.acknowledge_floor"]), "Hal");
        Now = Now.AddHours(1);
        var ack = R9Calc.Id(await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(hal.Client, h.Type, 6, "month"), "K3a: Hal acknowledges 6 months"));
        var db = await R12Rec.DbNowAsync(fx);
        R12Rec.IsDbClock(await AcknowledgedAtAsync(h.W.X.Org, "id = @a", ("a", ack)), db, Now, "K3a: acknowledged_at of the holder acknowledgment");
    }

    [Fact] // K3b (red, sibling: the proposal path): the acknowledgment written by a proposal of a verb holder is stamped on the database clock (today the API clock)
    public async Task CR2_3_Sibling_GivenHostClockAhead_WhenProposerAcknowledges_ThenAcknowledgedAtIsDatabaseClock()
    {
        var h = await WorldAsync("cr23b");
        var hap = await R2Pack.PersonAsync(fx, h.W.X, await R4P.RoleAsync(h.W.X, ["records.view", "records.administer", "retention.acknowledge_floor"]), "Hap");
        Now = Now.AddHours(1);
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.ProposeAsync(hap.Client, R2Pack.ProposalBody(h.Type, 6, "month", ackReason: R6Ret.ArchiveReason)),
            "K3b: Hap proposes 6 months with an acknowledgment"));
        var db = await R12Rec.DbNowAsync(fx);
        R12Rec.IsDbClock(await AcknowledgedAtAsync(h.W.X.Org, "proposal_id = @p", ("p", proposal)), db, Now, "K3b: acknowledged_at of the proposal's acknowledgment");
    }

    [Fact] // K3c (guard, cross-org): Bravo acknowledging for Alpha's type is refused; no acknowledgment row in Alpha
    public async Task CR2_3_CrossOrg_GivenBravo_WhenAcknowledgesAlphaType_ThenRefusedNoRow()
    {
        var h = await WorldAsync("cr23x");
        var bravo = await R12R6.BravoAsync(fx, "cr23x");
        var res = await R6Ret.AcknowledgeAsync(bravo.AdminA, h.Type, 6, "month");
        Assert.False(res.IsSuccessStatusCode, $"K3c: Bravo's acknowledgment of the Alpha-only pack type is refused: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await R6Ret.AckRowsAsync(fx, h.W.X.Org, h.Type));
    }
}
