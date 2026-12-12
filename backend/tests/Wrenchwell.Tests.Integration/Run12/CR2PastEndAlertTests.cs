using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 self-close review round 2 (QA32; head 832b2ab0): code_review_r2_832b2ab0.json finding 4 under the Developer disposition CR2-4
/// (nit; the past-end alert skips the system actor and uses the supervisors). Re-read on disk at the head: PermitExpiry.PastEndAlertAsync
/// (WorkOrderPermits.cs:250) does build `new List&lt;Guid&gt; { p.EnteredBy }` without the system-actor check, BUT the list then goes through
/// WorkOrderNotices.PermitNoticeAsync -> RegisteredNoticeAsync, which drops Guid.Empty and SystemActor.Id before notifying
/// (WorkOrderNotices.cs:122), and the site's Supervisor holders are always added (:252); the claimant already skips the system actor (:235).
/// The review's failure scenario (a notification row for the system actor) is therefore NOT reproduced: these cases are guards that pin the
/// rule the fix keeps. QA contract:
/// A4a. (guard, the review's scenario) P-0462 on Tank T-4 (asset, no work order) is entered by Luis, signed by Dana, then its entered_by is set to
///      the system actor (set-up SQL, triggers off: the stand-in for a job- or pack-created permit) and it passes its end. The expiry job: no
///      notification to the system actor; the site Supervisor and Dana (slot 1 signer) one each; Luis none; exactly one
///      workorders.permit.past_end_alert_sent; the reminder_log claim names the Supervisor, never the system actor.
/// A4b. (guard, sibling) the same permit entered by Luis (a person): Luis, Dana and the Supervisor one each (SAF53 AC2 as before).
/// A4c. (guard, cross-org) Bravo's expiry run touches nothing of Alpha: P-0464 stays current, no alert row, no notification.
/// Synthetic data; R12Prc.NowWorldAsync (database clock world); DbTimesAsync moves the permit's issue/expiry on the database clock.
/// </summary>
public sealed class CR2PastEndAlertTests(TestDatabase fx)
{
    private sealed record P(World W, R2Pack.Person Sup, Guid Permit);

    private async Task<P> PastEndAsync(string key, string number, bool systemEntered)
    {
        var w = await R12Prc.NowWorldAsync(fx, key);
        var sup = await R12Prc.SiteSupervisorAsync(fx, w.X);
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, number);
        if (systemEntered)
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order_permit SET entered_by = @s WHERE id = @p", ("s", SystemActor.Id), ("p", p));
        await DbTimesAsync(fx, w.X.Org, p, -241, -1);
        return new P(w, sup, p);
    }

    private Task<long> ClaimsForAsync(Guid org, Guid permit, Guid user) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.reminder_log WHERE item_id = @p AND recipient_user_id = @u", ("p", permit), ("u", user));

    [Fact] // A4a (guard, review scenario not reproduced): a system-entered permit past its end alerts the Supervisor and the slot 1 signer, never the system actor
    public async Task CR2_4_GivenSystemEnteredPermitPastEnd_WhenExpiryRuns_ThenSupervisorsAlertedNeverSystemActor()
    {
        var k = await PastEndAsync("cr24a", "P-0462", systemEntered: true);
        await R5.PermitExpiryAsync(k.W.X.Org, Now);
        Assert.Equal("expired", await StatusAsync(fx, k.W.X.Org, k.Permit));
        Assert.Equal(0L, await R12Prc.NoticesAboutAsync(fx, k.W.X.Org, k.Permit, SystemActor.Id));
        Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, k.W.X.Org, k.Permit, k.Sup.Id));
        Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, k.W.X.Org, k.Permit, k.W.Dana.Id));
        Assert.Equal(0L, await R12Prc.NoticesAboutAsync(fx, k.W.X.Org, k.Permit, k.W.Luis.Id));
        Assert.Equal(1L, await AuditAsync(fx, k.W.X.Org, R12Prc.PastEndAlertSent, k.Permit));
        Assert.Equal(0L, await ClaimsForAsync(k.W.X.Org, k.Permit, SystemActor.Id));
        Assert.Equal(1L, await ClaimsForAsync(k.W.X.Org, k.Permit, k.Sup.Id));
    }

    [Fact] // A4b (guard, sibling): a person-entered permit past its end alerts the enterer, the slot 1 signer and the Supervisor once each
    public async Task CR2_4_Sibling_GivenPersonEnteredPermitPastEnd_WhenExpiryRuns_ThenEntererSignerSupervisorAlerted()
    {
        var k = await PastEndAsync("cr24b", "P-0463", systemEntered: false);
        await R5.PermitExpiryAsync(k.W.X.Org, Now);
        foreach (var u in new[] { k.W.Luis.Id, k.W.Dana.Id, k.Sup.Id }) Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, k.W.X.Org, k.Permit, u));
        Assert.Equal(0L, await R12Prc.NoticesAboutAsync(fx, k.W.X.Org, k.Permit, SystemActor.Id));
        Assert.Equal(1L, await AuditAsync(fx, k.W.X.Org, R12Prc.PastEndAlertSent, k.Permit));
    }

    [Fact] // A4c (guard, cross-org): Bravo's expiry run leaves Alpha's past-end permit current, with no alert and no notification
    public async Task CR2_4_CrossOrg_GivenBravoExpiryRun_ThenAlphaPermitUntouched()
    {
        var k = await PastEndAsync("cr24x", "P-0464", systemEntered: true);
        var bravo = await BravoAsync(fx, "cr24x");
        await R5.PermitExpiryAsync(bravo.Org, Now);
        Assert.Equal("current", await StatusAsync(fx, k.W.X.Org, k.Permit));
        Assert.Equal(0L, await AuditAsync(fx, k.W.X.Org, R12Prc.PastEndAlertSent, k.Permit));
        Assert.Equal(0L, await R12Prc.NoticesAboutAsync(fx, k.W.X.Org, k.Permit, k.Sup.Id));
    }
}
