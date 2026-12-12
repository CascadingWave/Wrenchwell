using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1b (QA, red first): minimum-wait clocks PEN-03 (AC1 to AC6; AC7 is in ClockTemplateR9Tests) through the clock close route
/// (work_orders.close) and the order cancel transition, on the mutable-clock host (R9Clk K1). Synthetic data. Red until R1b: the template
/// refuses the minimum-wait fields and unit hours, the read model has no earliestCloseAt.
/// QA readings (stated): the close refusal is 409 with code clk_minwait_not_elapsed and the exact entry text; the reason-mode refusal is 422
/// with "Give a reason of at least 10 characters"; the close event is the existing workorders.clock.stopped and carries early_close true.
/// </summary>
public sealed class ClockMinWaitTests(TestDatabase fx)
{
    private const string MinWait = "clk_minwait_not_elapsed";

    private static Dictionary<string, object?> FireWatch(string mode, int wait = 1, string unit = "hours", int length = 24) =>
        Version(length, unit: "hours", minWaitLength: wait, minWaitUnit: unit, earlyClose: mode);

    private static async Task<(R9Calc.Ctx X, Guid Wo, Guid Clock)> StartedAsync(TestDatabase fx, string key, string mode, DateTimeOffset start, Dictionary<string, object?>? version = null)
    {
        var x = await CtxAsync(fx, key, start.AddMinutes(1));
        var t = R1b.Id(await TemplateAsync(x.AdminA, version ?? FireWatch(mode)));
        var wo = await OrderAsync(fx, x);
        return (x, wo, R1b.Id(await StartOkAsync(x.AdminA, wo, t, start)));
    }

    // ============================================================================ AC1: block mode

    [Fact] // PEN-03-AC1 (source acceptance): a block-mode fire watch started 2027-06-10 14:30 CDT: closing at 15:00 CDT is refused 409 clk_minwait_not_elapsed "This clock cannot be closed before 2027-06-10 15:30 CDT." with no audit and no status change; at 15:31 CDT it closes
    public async Task PEN03_AC1_GivenBlockModeWait_WhenClosedEarlyThenAfter_ThenRefusedThenClosed()
    {
        var (x, wo, clock) = await StartedAsync(fx, "mw-ac1", "block", Utc(2027, 6, 10, 19, 30));
        var view = await InstanceAsync(x.AdminA, clock);
        Assert.Equal(Utc(2027, 6, 10, 20, 30), Instant(view["earliestCloseAt"]));
        Assert.Equal("block", (string?)view["earlyCloseMode"]);

        Now = Utc(2027, 6, 10, 20);
        await R9Calc.RefusedAsync(await CloseAsync(x.AdminA, wo, clock, "Fire watch finished early"), 409, MinWait, "This clock cannot be closed before 2027-06-10 15:30 CDT.", "close at 15:00 CDT");
        Assert.Equal("running", (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
        Assert.Equal(0L, await ClockAuditAsync(fx, x.Org, Stopped, clock));

        Now = Utc(2027, 6, 10, 20, 31);
        await R9Calc.OkAsync(await CloseAsync(x.AdminA, wo, clock, "Fire watch complete, area cold"), "close at 15:31 CDT");
        Assert.Equal("closed", (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
        Assert.Equal(1L, await ClockAuditAsync(fx, x.Org, Stopped, clock));
    }

    [Fact] // PEN-03 SME (Walter Fontaine): a block-mode wait cannot be bypassed with an ordinary close permission plus a long reason
    public async Task PEN03_AC1_GivenBlockMode_WhenClosedEarlyWithLongReason_ThenStillRefused()
    {
        var (x, wo, clock) = await StartedAsync(fx, "mw-ac1b", "block", Utc(2027, 6, 10, 19, 30));
        Now = Utc(2027, 6, 10, 20, 29);
        await R9Calc.RefusedAsync(await CloseAsync(x.AdminA, wo, clock, "Supervisor says the hot work was cancelled before it started"), 409, MinWait, null, "one minute early");
    }

    // ============================================================================ AC2: reason mode

    [Fact] // PEN-03-AC2: reason mode: an early close with "Hot work cancelled" succeeds and its audit row has early_close true and the reason; "no" is refused 422 "Give a reason of at least 10 characters"
    public async Task PEN03_AC2_GivenReasonMode_WhenClosedEarly_ThenReasonOfMinimumLengthNeeded()
    {
        var (x, wo, clock) = await StartedAsync(fx, "mw-ac2", "reason", Utc(2027, 6, 10, 19, 30));
        var t2 = R1b.Id(await TemplateAsync(x.AdminA, FireWatch("reason")));
        var wo2 = await OrderAsync(fx, x);
        var clock2 = R1b.Id(await StartOkAsync(x.AdminA, wo2, t2, Utc(2027, 6, 10, 19, 30)));
        Now = Utc(2027, 6, 10, 20);

        await R9Calc.OkAsync(await CloseAsync(x.AdminA, wo, clock, "Hot work cancelled"), "early close with a reason");
        var text = await ClockAuditTextAsync(fx, x.Org, Stopped, clock);
        Assert.Matches(@"""early_close""\s*:\s*true", text);
        Assert.Contains("Hot work cancelled", text, StringComparison.Ordinal);

        await R9Calc.RefusedAsync(await CloseAsync(x.AdminB, wo2, clock2, "no"), 422, null, "Give a reason of at least 10 characters", "short reason");
        Assert.Equal("running", (string?)(await ClockRowAsync(fx, x.Org, clock2))["deadline_status"]);
    }

    // ============================================================================ AC3: cancelling the order cannot end the wait

    [Fact] // PEN-03-AC3: 20 minutes into a 60-minute blocked wait, cancelling the work order is refused 409 clk_minwait_not_elapsed naming the clock and the time it may close; order and clock unchanged
    public async Task PEN03_AC3_GivenRunningBlockedWait_WhenOrderCancelled_ThenRefusedAndUnchanged()
    {
        var (x, wo, clock) = await StartedAsync(fx, "mw-ac3", "block", Utc(2027, 6, 10, 19, 30));
        Now = Utc(2027, 6, 10, 19, 50);
        var view = await WoQa.ViewAsync(x.AdminA, wo);
        var status = (string?)view["status"];
        var reason = await fx.ListValueAsync(x.Org, WoQa.ListCancel, "duplicate");
        var body = await R9Calc.RefusedAsync(await WoQa.MoveAsync(x.AdminA, wo, WoQa.Transition("cancel", WoQa.Rv(view), reason, "Duplicate of another order")), 409, MinWait,
            "15:30 CDT", "cancel the order during the wait");
        Assert.Contains(clock.ToString(), body, StringComparison.OrdinalIgnoreCase); // names the clock
        Assert.Equal(status, (string?)(await WoQa.ViewAsync(x.AdminA, wo))["status"]);
        Assert.Equal("running", (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
    }

    // ============================================================================ AC4: days across a clock change

    [Fact] // PEN-03-AC4: min wait 2 days, started 2027-03-13 09:00 CST: earliest_close_at is 2027-03-15 09:00 CDT (14:00Z), two local days at the same local time, not 48 real hours
    public async Task PEN03_AC4_GivenTwoDayWaitAcrossSpringChange_WhenRead_ThenSameLocalTimeTwoDaysLater()
    {
        var (x, _, clock) = await StartedAsync(fx, "mw-ac4", "block", Utc(2027, 3, 13, 15), Version(30, minWaitLength: 2, minWaitUnit: "days", earlyClose: "block"));
        var view = await InstanceAsync(x.AdminA, clock);
        Assert.Equal(Utc(2027, 3, 15, 14), Instant(view["earliestCloseAt"]));
        Assert.Equal(Utc(2027, 3, 15, 14), Instant((await ClockRowAsync(fx, x.Org, clock))["earliest_close_at"]));
    }

    // ============================================================================ AC5: isolation (the wait time is not revealed)

    [Fact] // PEN-03-AC5: a user of B and an out-of-site administrator of A closing A's blocked clock get 404 (never the 409 text: the wait time is not revealed); A's own user closes after the wait (negative control)
    public async Task PEN03_AC5_GivenStrangers_WhenClosingBlockedClock_Then404WithoutWaitText()
    {
        var (a, wo, clock) = await StartedAsync(fx, "mw-ac5a", "block", Utc(2027, 6, 10, 19, 30));
        var b = await CtxAsync(fx, "mw-ac5b", Utc(2027, 6, 10, 20));
        foreach (var (who, c) in new[] { ("org B", b.AdminA), ("out of site", a.OutOfSite) })
        {
            var body = await R9Calc.RefusedAsync(await CloseAsync(c, wo, clock, "Fire watch finished early"), 404, null, null, who);
            Assert.DoesNotContain(MinWait, body, StringComparison.Ordinal);
            Assert.DoesNotContain("15:30", body, StringComparison.Ordinal);
        }

        Now = Utc(2027, 6, 10, 20, 31);
        await R9Calc.OkAsync(await CloseAsync(a.AdminA, wo, clock, "Fire watch complete, area cold"), "owner closes after the wait");
    }

    // ============================================================================ AC6: audit in the same transaction

    [Fact] // PEN-03-AC6: a reason-mode early close writes its close audit row with early_close true in the same transaction; with a failing audit insert the clock stays running
    public async Task PEN03_AC6_GivenReasonModeEarlyClose_WhenAuditFails_ThenClockStaysRunning()
    {
        var (x, wo, clock) = await StartedAsync(fx, "mw-ac6", "reason", Utc(2027, 6, 10, 19, 30));
        Now = Utc(2027, 6, 10, 20);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, Stopped, () => CloseAsync(x.AdminA, wo, clock, "Hot work cancelled by the client"));
        Assert.False(res.IsSuccessStatusCode, $"the close fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal("running", (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(x.AdminA, wo, clock, "Hot work cancelled by the client")).StatusCode);
        Assert.Matches(@"""early_close""\s*:\s*true", await ClockAuditTextAsync(fx, x.Org, Stopped, clock));
    }
}
