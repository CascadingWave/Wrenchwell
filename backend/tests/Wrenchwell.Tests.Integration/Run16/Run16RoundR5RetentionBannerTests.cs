using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-36 (F1720, D22; spec R5 4.6): GET /work-orders/{id}/retention (RetentionBannerService.BannerAsync). While the daily pass has
/// not stamped a work order (no rules.retention_stamp row) but every applicable slot has its end date (RetentionSlotsResult.ComputedRetainUntil
/// set), the banner answers retainUntil = the computed end and text = PackRetentionTexts.Computed ("Computed from the record's anchor dates; the
/// nightly retention pass records it"); text = PackRetentionTexts.NoEndDate ("No end date: an anchor date of this record is not recorded yet")
/// only while a slot lacks its anchor; a stamped order shows its stamped date with no text. A read never writes a stamp. World: the Run 13 R3
/// FLT-21 vehicle file (Fleet pack, work_order slot 1 closed + 12 months, slot 2 asset.disposed + 6 months, class vehicle); closing and
/// disposal dates by set-up SQL. Red first: AC1 (today null and "No end date"); AC2 and AC3 are pins.
/// </summary>
public sealed class Run16RoundR5RetentionBannerTests(TestDatabase fx)
{
    public const string ComputedText = "Computed from the record's anchor dates; the nightly retention pass records it";
    public const string NoEndDateText = "No end date: an anchor date of this record is not recorded yet";

    private sealed record Rw(Pi P, Guid Wo);

    /// <summary>WO-2027-0388 on TRK-101 closed 10 March 15:00 Chicago (no pass).</summary>
    private async Task<Rw> ClosedOrderAsync(string key)
    {
        var p = await InspectionWorldAsync(fx, key, At(3, 1, 8));
        var wo = await F3.OrderAsync(fx, p.W, p.Trk101, await TypeAsync(fx, p.Org, "corrective"), "WO-2027-0388 Air leak repair");
        await ClosedAtAsync(fx, wo, At(3, 10, 15));
        return new Rw(p, wo);
    }

    private Task<long> StampsAsync(Guid org, Guid wo) => fx.CountAsync(org, "SELECT count(*) FROM rules.retention_stamp WHERE record_id = @w", ("w", wo));

    private Task<long> SlotStampRowsAsync(Guid org, Guid wo) => fx.CountAsync(org, "SELECT count(*) FROM rules.retention_anchor_stamp WHERE record_id = @w", ("w", wo));

    [Fact] // FX16-36-AC1 (red first: null and "No end date" today): closed 10 March and disposed 15 September Y+1, no pass yet: retainUntil is the longer slot end (15 March Y+2), text is the computed sentence, and no stamp row exists after the read (two reads)
    public async Task FX16_36_AC1_GivenAnchoredUnstampedOrder_WhenBannerRead_ThenComputedEndAndNoStampWritten()
    {
        var r = await ClosedOrderAsync("r16r5rb1");
        await DisposedOnAsync(fx, r.P.Trk101, Date(9, 15, 1));
        Now = At(9, 16, 6, yearOffset: 1);

        var view = await WoRetentionAsync(r.P.Dana, r.Wo);
        Assert.Equal(["1|" + R5.Iso(Date(3, 10, 1)), "2|" + R5.Iso(Date(3, 15, 2))], Slots(view));
        Assert.Equal(R5.Iso(Date(3, 15, 2)), RetainUntil(view));
        Assert.Equal(ComputedText, R9Calc.S(view, "text"));
        _ = await WoRetentionAsync(r.P.Dana, r.Wo);
        Assert.Equal(0L, await StampsAsync(r.P.Org, r.Wo));
        Assert.Equal(0L, await SlotStampRowsAsync(r.P.Org, r.Wo));
    }

    [Fact] // FX16-36-AC1 (the computed end equals what the pass then records): after the read, the pass stamps the same date; the banner then shows the stamped date with no text
    public async Task FX16_36_AC1_GivenComputedEnd_WhenPassRuns_ThenStampEqualsComputed()
    {
        var r = await ClosedOrderAsync("r16r5rb1p");
        await DisposedOnAsync(fx, r.P.Trk101, Date(9, 15, 1));
        Now = At(9, 16, 6, yearOffset: 1);
        var computed = RetainUntil(await WoRetentionAsync(r.P.Dana, r.Wo));

        await PassAsync(r.P.Dana, At(9, 16, 7, yearOffset: 1));
        var stamped = await WoRetentionAsync(r.P.Dana, r.Wo);
        Assert.Equal(computed, RetainUntil(stamped));
        Assert.Equal(1L, await StampsAsync(r.P.Org, r.Wo));
    }

    [Fact] // FX16-36-AC2 (pin): slot 2 (disposal) not anchored (TRK-101 in service): retainUntil null and the text is "No end date: ..."
    public async Task FX16_36_AC2_GivenMissingAnchor_WhenBannerRead_ThenNoEndDate()
    {
        var r = await ClosedOrderAsync("r16r5rb2");
        Now = At(3, 11, 9);
        var view = await WoRetentionAsync(r.P.Dana, r.Wo);
        Assert.Null(RetainUntil(view));
        Assert.Equal(NoEndDateText, R9Calc.S(view, "text"));
        Assert.Equal(0L, await StampsAsync(r.P.Org, r.Wo));
    }

    [Fact] // FX16-36-AC3 (pin): the order is stamped (disposal, then the pass): the stamped date with no computed and no "No end date" text
    public async Task FX16_36_AC3_GivenStampedOrder_WhenBannerRead_ThenStampedDateWithoutText()
    {
        var r = await ClosedOrderAsync("r16r5rb3");
        await DisposedOnAsync(fx, r.P.Trk101, Date(9, 15, 1));
        await PassAsync(r.P.Dana, At(9, 16, 6, yearOffset: 1));
        var view = await WoRetentionAsync(r.P.Dana, r.Wo);
        Assert.Equal(R5.Iso(Date(3, 15, 2)), RetainUntil(view));
        var text = R9Calc.S(view, "text");
        Assert.True(text is null || text == "null", "a stamped order shows no computed or no-end-date text: " + text);
    }

    [Fact] // FX16-36-AC3 (isolation with a control): Bravo's administrator reads Alpha's anchored, unstamped order: the unknown-id 404 body (never the computed date); control: Dana reads it (200)
    public async Task FX16_36_AC3_GivenBravoAdministrator_WhenBannerRead_Then404AndControl()
    {
        var r = await ClosedOrderAsync("r16r5rb4");
        await DisposedOnAsync(fx, r.P.Trk101, Date(9, 15, 1));
        var bravo = await F2.BravoFleetAsync(fx, r.P.W, "r16r5rb4");
        Now = At(9, 16, 6, yearOffset: 1);
        await SameNotFoundAsync(() => bravo.AdminA.GetAsync(WoRetentionPath(Guid.CreateVersion7())), () => bravo.AdminA.GetAsync(WoRetentionPath(r.Wo)), "Bravo retention");
        await R9Calc.OkAsync(await r.P.Dana.GetAsync(WoRetentionPath(r.Wo)), "control: Dana reads the banner");
        Assert.Equal(0L, await StampsAsync(r.P.Org, r.Wo));
    }
}
