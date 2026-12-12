using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R-FIX2 (QA, red first): the clock items of the orchestrator's R1 fix round 2 review (CR-d, CR-e), on the mutable-clock host (R9Clk K1;
/// America/Chicago sites). Synthetic data. QA readings (stated):
/// Q1. CR-d: the proposal's due_after is read from the proposal answer (ClockVersionChangeView.dueAfter); it must keep the paused days exactly
///     as the approval does (R1FIX CR4 (b) numbers: v1 30 days, v2 45 days from 03-15, start 03-12, paused 03-13 to 03-18 -> 05-01).
/// Q2. CR-e: capped 29 days with cap 30 (pause extends the cap) and one extension allowed (extension cap 30), so the correction bound is
///     original start + 30 days. Started 03-01 (due 03-30, cap 03-31), paused 03-05 to 03-15 (due 04-09, cap 04-10); a one-day correction of the
///     start to 02-28 gives due 04-08, inside the paused-shifted bound 04-09 (02-28 + 30 + 10) but past the unshifted 03-30.
/// </summary>
public sealed class RFix2ClockTests(TestDatabase fx)
{
    // ============================================================================ CR-d: the proposal keeps the pauses

    [Fact] // RFIX2 CR-d: v1 30 days, v2 45 days (from 03-15); started 03-12, paused 03-13 to 03-18 (due 04-16); the proposed move to v2 states due_after 2027-05-01 (04-26 plus the 5 paused days), the due the approval would set
    public async Task RFIX2_CRd_GivenPausedDayClock_WhenVersionChangeProposed_ThenDueAfterKeepsThePausedDays()
    {
        var x = await CtxAsync(fx, "rf2-crd", Utc(2027, 1, 1, 16));
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(30, pauseAllowed: true)));
        Now = Utc(2027, 3, 10, 16);
        await R9Calc.OkAsync(await PublishAsync(x.AdminA, t, Version(45, effectiveFrom: D(2027, 3, 15), pauseAllowed: true)), "publish version 2");
        var v2 = await VersionIdAsync(x.AdminA, t, 2);
        var wo = await OrderAsync(fx, x);
        Now = Utc(2027, 3, 12, 16, 5);
        var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 3, 12, 16)));
        Now = Utc(2027, 3, 13, 16);
        await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Appliance mothballed"), "pause");
        Now = Utc(2027, 3, 18, 16);
        await R9Calc.OkAsync(await ResumeAsync(x.AdminA, wo, clock), "resume");
        Assert.Equal(D(2027, 4, 16), LocalDate((await DeadlineAsync(x.AdminA, wo, clock))["dueLocalDate"])); // control

        Now = Utc(2027, 3, 20, 16);
        var proposal = await R9Calc.OkAsync(await ProposeAsync(x.AdminA, clock, v2), "propose v2");

        Assert.Equal(D(2027, 4, 16), LocalDate(proposal["dueBefore"]));
        Assert.True(LocalDate(proposal["dueAfter"]) == D(2027, 5, 1), $"the proposal's due after keeps the 5 paused days (04-26 + 5), as the approval does: {proposal.ToJsonString()}");
        Assert.Equal(false, (bool?)proposal["shortens"]);
    }

    // ============================================================================ CR-e: the correction bound moves with the paused span

    [Fact] // RFIX2 CR-e: capped 29 days, cap 30, pause extends the cap, one extension (cap 30); started 03-01, paused 10 days (due 04-09); the start corrected one day earlier (02-28): 2xx, due 2027-04-08
    public async Task RFIX2_CRe_GivenPauseExtendsCap_WhenOneDayCorrection_ThenAcceptedWithinShiftedBound()
    {
        var x = await CtxAsync(fx, "rf2-cre", Utc(2027, 1, 1, 16));
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(29, kind: "capped", capDays: 30, pauseAllowed: true, pauseExtendsCap: true, extensionMaxCount: 1, extensionCapDays: 30)));
        var wo = await OrderAsync(fx, x);
        Now = Utc(2027, 3, 1, 16, 5);
        var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 3, 1, 16)));
        Assert.Equal(D(2027, 3, 30), LocalDate((await DeadlineAsync(x.AdminA, wo, clock))["dueLocalDate"])); // control
        Now = Utc(2027, 3, 5, 16);
        await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Appliance mothballed"), "pause");
        Now = Utc(2027, 3, 15, 16);
        await R9Calc.OkAsync(await ResumeAsync(x.AdminA, wo, clock), "resume");
        Assert.Equal(D(2027, 4, 9), LocalDate((await DeadlineAsync(x.AdminA, wo, clock))["dueLocalDate"])); // control: 03-30 + 10

        Now = Utc(2027, 3, 16, 16);
        var res = await R1b.CorrectAsync(x.AdminA, wo, clock, Utc(2027, 2, 28, 16), "Crew log shows the leak was found a day earlier");

        Assert.True(res.IsSuccessStatusCode, $"a one-day correction inside the bound moved by the 10 paused days is accepted: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(D(2027, 4, 8), LocalDate((await DeadlineAsync(x.AdminA, wo, clock))["dueLocalDate"]));
    }
}
