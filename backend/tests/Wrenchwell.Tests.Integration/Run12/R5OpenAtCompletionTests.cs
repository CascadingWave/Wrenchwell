using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R5 (QA22, red first): SAF-44 open lockout alert at completion (Functional Spec Safety R5 3.1, 4 OpenLockoutJobs; Addendum S16, D4;
/// F504). The sweep finds open lockout_record rows whose linked work order is Completed or Closed, notifies the site supervisors and Safety
/// Coordinator holders (lockout_open_at_completion, key lockout_open_at_completion:{recordId}:{site-local date}), writes one
/// records.lockoutrecord.open_at_completion per key and never changes a record or the order; entries stay writable after the order is Closed;
/// the record leaves the open list when closed. Contract: R12LockoutSupport.cs L1 to L5. Isolation (SAF-44-AC5) is in R5LockoutIsolationTests;
/// D4 in code (SAF-44-AC6) is Run12RoundR5Tests.Y1.
/// </summary>
public sealed class R5OpenAtCompletionTests(TestDatabase fx)
{
    private sealed record Job(W W, Guid Wo, Guid Rec, Guid T044);

    /// <summary>LR-0007 on WO-1042 (pinned) opened by Ana at 07:10; Ben's T-044 applied at 07:20; the order completed by set-up SQL unless <paramref name="complete"/> is false.</summary>
    private async Task<Job> JobAsync(string key, bool complete = true)
    {
        var w = await WorldAsync(fx, key);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        Now = Mar8(7, 20);
        var t044 = await AppliedAsync(w.Ben.Client, rec, "T-044", "tag", "Air supply valve", "pneumatic");
        if (complete) await CompletedBySqlAsync(fx, wo);
        return new Job(w, wo, rec, t044);
    }

    // ============================================================================ AC1

    [Fact] // SAF-44-AC1: Ana completes WO-1042 through the closeout at 15:10 local with T-044 still applied (the completion succeeds); the sweep at 21:15Z notifies Carla and Dev once each (key lockout_open_at_completion:{rec}:2027-03-08), writes records.lockoutrecord.open_at_completion, and LR-0007 is on the open list
    public async Task SAF44_AC1_GivenOpenLockout_WhenOrderCompletedAndSwept_ThenAlertNotBlock()
    {
        var w = await WorldAsync(fx, "44ac1");
        Now = Mar8(6, 30);
        var wo = await R12Proc.OrderOnAsync(fx, w.X, w.Press4, "WO-1042 replace platen seal");
        var assign = await R12Proc.AssignAsync(w.X.AdminA, wo, w.Ana.Id);
        if (assign.StatusCode == HttpStatusCode.Conflict) assign = await R12Proc.AssignAsync(w.X.AdminA, wo, w.Ana.Id, ack: true, reason: "Press crew lead (QA)");
        Assert.True(assign.IsSuccessStatusCode, $"assign Ana: {(int)assign.StatusCode} {await assign.Content.ReadAsStringAsync()}");
        await R12Proc.StartedAsync(w.L, wo, w.Ana);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        Now = Mar8(7, 20);
        await AppliedAsync(w.Ben.Client, rec, "T-044", "tag", "Air supply valve", "pneumatic");

        Now = Mar8(15, 10);
        await R6aQa.OkOrCreatedAsync(await R6aQa.CompleteViaCloseoutAsync(w.Ana.Client, wo, "nothing_found"), "Ana completes WO-1042 with the lockout still open");
        Assert.Equal("completed", await WoStatusAsync(fx, w.Org, wo));

        await OpenSweepAsync(w.Org, Utc(2027, 3, 8, 21, 15));
        var key = $"lockout_open_at_completion:{rec}:2027-03-08";
        Assert.Equal([key], await KeysAsync(fx, w.Org, OpenAtCompletionType, w.Carla.Id));
        Assert.Equal([key], await KeysAsync(fx, w.Org, OpenAtCompletionType, w.Dev.Id));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.Org, OpenAtCompletion, rec));
        Assert.Contains(rec, await ItemIdsAsync(await OpenListAsync(w.Carla.Client, w.Site), "Carla's open list"));
        Assert.Equal("open", await RecordStatusAsync(fx, w.Org, rec));
        Assert.Equal("completed", await WoStatusAsync(fx, w.Org, wo));
    }

    // ============================================================================ AC2

    [Fact] // SAF-44-AC2: WO-1042 Closed 2027-03-09 08:00 with LR-0007 open: Ben's removal at 08:30 is accepted, Carla closes the record (records.packrecord.closed) and it leaves the open list
    public async Task SAF44_AC2_GivenClosedOrder_WhenRemovingAndClosing_ThenAcceptedAndOffList()
    {
        var j = await JobAsync("44ac2");
        Now = Mar9(8);
        await ClosedBySqlAsync(fx, j.Wo);
        Now = Mar9(8, 30);
        await R9Calc.OkAsync(await RemoveAsync(j.W.Ben.Client, j.Rec, j.T044), "Ben removes T-044 after the order closed");
        await ReleasedAsync(j.W.Ana.Client, j.Rec, j.W.Ben.Id);
        Assert.Contains(j.Rec, await ItemIdsAsync(await OpenListAsync(j.W.Carla.Client, j.W.Site), "open list before the close"));
        await R9Calc.OkAsync(await CloseAsync(j.W.Carla.Client, j.Rec), "Carla closes the record");
        Assert.Equal(1L, await R12Insp.AuditNamingAsync(fx, j.W.Org, PackClosed, j.Rec));
        Assert.DoesNotContain(j.Rec, await ItemIdsAsync(await OpenListAsync(j.W.Carla.Client, j.W.Site), "open list after the close"));
        Assert.Equal("closed", await WoStatusAsync(fx, j.W.Org, j.Wo));
    }

    // ============================================================================ AC3

    [Fact] // SAF-44-AC3: Carla closing with T-044 applied is 409 close_requirements_open "Device T-044 is still applied."; the record stays on the open list
    public async Task SAF44_AC3_GivenAppliedDevice_WhenClosing_Then409StillListed()
    {
        var j = await JobAsync("44ac3");
        await ReleasedAsync(j.W.Ana.Client, j.Rec, j.W.Ben.Id);
        await R9Calc.RefusedAsync(await CloseAsync(j.W.Carla.Client, j.Rec), 409, CloseOpen, "Device T-044 is still applied.", "close with T-044 applied");
        Assert.Contains(j.Rec, await ItemIdsAsync(await OpenListAsync(j.W.Carla.Client, j.W.Site), "open list"));
    }

    // ============================================================================ AC4

    [Fact] // SAF-44-AC4: after the 21:15Z alert, a sweep at 22:00Z the same local day adds nothing; on 2027-03-09 14:00Z one new notice each with a key ending 2027-03-09; one audit row per key
    public async Task SAF44_AC4_GivenStillOpen_WhenSweptAgain_ThenOnePerLocalDay()
    {
        var j = await JobAsync("44ac4");
        await OpenSweepAsync(j.W.Org, Utc(2027, 3, 8, 21, 15));
        await OpenSweepAsync(j.W.Org, Utc(2027, 3, 8, 22, 0), times: 2);
        Assert.Single(await KeysAsync(fx, j.W.Org, OpenAtCompletionType, j.W.Carla.Id));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, j.W.Org, OpenAtCompletion, j.Rec));

        await OpenSweepAsync(j.W.Org, Utc(2027, 3, 9, 14, 0));
        foreach (var who in new[] { j.W.Carla, j.W.Dev })
        {
            var keys = await KeysAsync(fx, j.W.Org, OpenAtCompletionType, who.Id);
            Assert.Equal(2, keys.Count);
            Assert.EndsWith(":2027-03-09", keys[^1], StringComparison.Ordinal);
        }

        Assert.Equal(2L, await R9Calc.AuditAsync(fx, j.W.Org, OpenAtCompletion, j.Rec));
    }

    [Fact] // SAF-44 controls: an open record on an order not completed, and a closed record on a completed order, get no alert
    public async Task SAF44_GivenOrderNotCompletedOrRecordClosed_WhenSwept_ThenNoAlert()
    {
        var open = await JobAsync("44ctl", complete: false);
        await OpenSweepAsync(open.W.Org, Utc(2027, 3, 8, 21, 15));
        Assert.Empty(await NoticeRowsAsync(fx, open.W.Org, OpenAtCompletionType));

        Now = Mar8(11, 0);
        await R9Calc.OkAsync(await RemoveAsync(open.W.Ben.Client, open.Rec, open.T044), "Ben removes T-044");
        await ReleasedAsync(open.W.Ana.Client, open.Rec, open.W.Ben.Id);
        await R9Calc.OkAsync(await CloseAsync(open.W.Carla.Client, open.Rec), "Carla closes the record");
        await CompletedBySqlAsync(fx, open.Wo);
        await OpenSweepAsync(open.W.Org, Utc(2027, 3, 8, 21, 30));
        Assert.Empty(await NoticeRowsAsync(fx, open.W.Org, OpenAtCompletionType));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, open.W.Org, OpenAtCompletion, open.Rec));
    }

    // ============================================================================ AC7

    [Fact] // SAF-44-AC7: with the open_at_completion audit refused for one record, that record gets no notice and no audit row while the other is alerted; the next cycle retries it
    public async Task SAF44_AC7_GivenAuditFailsForOneRecord_WhenSwept_ThenOthersUnaffectedAndRetried()
    {
        var j = await JobAsync("44ac7");
        Now = Mar8(7, 30);
        var wo2 = await OrderAsync(fx, j.W, j.W.Press5, "WO-1045 conveyor belt");
        // Developer set-up fix (R5 build): WO-1045 has no loto pin, so the record names the revision (L1: no pin, no revision, no reason is 422 procedure_required)
        var rec2 = await OpenAsync(j.W.Ana.Client, wo2, j.W.Rev);
        await AppliedAsync(j.W.Ana.Client, rec2, "L-140");
        await CompletedBySqlAsync(fx, wo2);

        await R12Prm.WithAuditRefusedForAsync(fx, j.W.Org, OpenAtCompletion, j.Rec, async () =>
        {
            await OpenSweepAsync(j.W.Org, Utc(2027, 3, 8, 21, 15));
            return 0;
        });
        var rows = await NoticeRowsAsync(fx, j.W.Org, OpenAtCompletionType);
        Assert.DoesNotContain(rows, r => r.Contains(j.Rec.ToString(), StringComparison.Ordinal));
        Assert.Equal(2, rows.Count(r => r.Contains(rec2.ToString(), StringComparison.Ordinal)));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, j.W.Org, OpenAtCompletion, j.Rec));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, j.W.Org, OpenAtCompletion, rec2));

        await OpenSweepAsync(j.W.Org, Utc(2027, 3, 8, 21, 20));
        Assert.Equal(2, (await NoticeRowsAsync(fx, j.W.Org, OpenAtCompletionType)).Count(r => r.Contains(j.Rec.ToString(), StringComparison.Ordinal)));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, j.W.Org, OpenAtCompletion, j.Rec));
    }
}
