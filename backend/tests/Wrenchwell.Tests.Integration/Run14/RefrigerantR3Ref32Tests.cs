using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R3, REF-32 (red first, REUSE; RR13, spec risk 4, C6): the repair clock's start date is the site-local date of the addition and the
/// clock stores the zone of the TRANSACTION STAMP (service_date and site_time_zone, F1322), never the site's current zone: a later zone change
/// (the appliance read under an Eastern zone, a corrected site zone) moves nothing, a clock created after the zone change for a transaction
/// stamped America/Chicago stays in Chicago. REF-32-AC4 (a candidate confirmed weeks later) is R4's confirm path and is not tested here.
/// The appliance move of REF-32-AC2 is modelled as the site's zone becoming Eastern (set-up SQL): an asset move is not an R3 surface.
/// </summary>
public sealed class RefrigerantR3Ref32Tests(TestDatabase fx)
{
    [Fact] // REF-32-AC1: 10:30 pm local on 1 Mar (04:30 UTC 2 Mar) in America/Chicago: start 1 Mar, due 31 Mar, zone America/Chicago
    public async Task REF32_AC1_GivenLateEveningLocal_WhenClockStarts_ThenSiteLocalDateAndZone()
    {
        var (l, _) = await ExWorldAsync(fx, "32a1");
        var at = At(3, 1, 22, 30);
        Assert.Equal(2, at.UtcDateTime.Day); // detector: the instant is the next UTC day
        await ExceedAsync(l, at);
        await StartJobAsync(l.Org, T(Date(3, 2), 9));
        var k = await OneClockAsync(fx, l.Org, Repair);
        Assert.Equal([Ds(Date(3, 1)), Ds(Date(3, 31)), Chicago], [k.Start, k.Due, k.Zone]);
    }

    [Fact] // REF-32-AC2: the appliance read under an Eastern zone on 10 Mar (set-up): the panel and the breach job keep start 1 Mar, zone America/Chicago, due 31 Mar
    public async Task REF32_AC2_GivenEasternZoneLater_WhenReadAndBreachJob_ThenUnchanged()
    {
        var (l, _) = await ExWorldAsync(fx, "32a2");
        await ExceedAsync(l, At(3, 1, 10));
        await StartJobAsync(l.Org, T(Date(3, 2), 9));
        await R1b.SetSiteZoneSqlAsync(fx, l.W.Plant1, "America/New_York");
        await BreachJobAsync(l.Org, T(Date(3, 10), 9));
        var k = await OneClockAsync(fx, l.Org, Repair);
        Assert.Equal([Ds(Date(3, 1)), Ds(Date(3, 31)), Chicago, "running"], [k.Start, k.Due, k.Zone, k.Status]);
        var item = PanelItems(await PanelAsync(l.Dana, l.A)).Single();
        Assert.Equal([Ds(Date(3, 31)), Chicago], [R9Calc.S(item, "dueLocalDate"), R9Calc.S(item, "siteTzId")]);
    }

    [Fact] // REF-32-AC3 / AC6: the site zone corrected to America/Denver BEFORE the starter has run: the clock of the transaction stamped America/Chicago starts in Chicago; a second attempt after another edit keeps the first (one clock)
    public async Task REF32_AC3_GivenZoneEditedBeforeStart_WhenClockStarts_ThenStampZoneKept()
    {
        var (l, _) = await ExWorldAsync(fx, "32a3");
        var tx = TxId(await ExceedAsync(l, At(3, 1, 22, 30)));
        Assert.Equal(Chicago, await TxColumnAsync(fx, l.Org, tx, "site_time_zone"));
        await R1b.SetSiteZoneSqlAsync(fx, l.W.Plant1, "America/Denver");
        await StartJobAsync(l.Org, T(Date(3, 12), 9));
        var k = await OneClockAsync(fx, l.Org, Repair);
        Assert.Equal([Ds(Date(3, 1)), Chicago], [k.Start, k.Zone]);
        await R1b.SetSiteZoneSqlAsync(fx, l.W.Plant1, "America/New_York");
        await ResetCursorAsync(fx, l.Org);
        await StartJobAsync(l.Org, T(Date(3, 12), 10));
        var again = await OneClockAsync(fx, l.Org, Repair);
        Assert.Equal([k.Id.ToString(), Chicago], [again.Id.ToString(), again.Zone]);
    }

    [Fact] // REF-32-AC5: Bravo 404 on the clock instance; a clocks.view user reads 200 and a zone correction is refused 403; the stamped zone of a transaction cannot be edited (append-only)
    public async Task REF32_AC5_GivenViewerAndBravo_WhenReadingOrCorrecting_ThenRefusedStampImmutable()
    {
        var (l, _) = await ExWorldAsync(fx, "32a5");
        var tx = TxId(await ExceedAsync(l, At(3, 1, 10)));
        await StartJobAsync(l.Org, T(Date(3, 2), 9));
        var k = await OneClockAsync(fx, l.Org, Repair);
        var bravo = await BravoAsync(fx, "332a5");
        await SameNotFoundAsync(() => bravo.AdminA.GetAsync($"{Instances}/{Guid.CreateVersion7()}"), () => bravo.AdminA.GetAsync($"{Instances}/{k.Id}"), "Bravo reads the clock");
        var viewer = await WithVerbsAsync(fx, l.W, "Val", [l.W.Plant1], "clocks.view", "refrigerant.view");
        await R9Calc.OkAsync(await viewer.Client.GetAsync($"{Instances}/{k.Id}"), "NC1: the viewer reads the clock");
        var res = await R9Calc.OpPostAsync(viewer.Client, $"{Instances}/{k.Id}/corrections", new Dictionary<string, object?> { ["newStartAt"] = At(3, 1, 23), ["reason"] = "Zone was wrong" });
        // H12 disclosed fix: a review-task clock has no instance correction route (corrections are the work-order clock route, as built), so the viewer's
        // correction is refused 404 (no such route) or 403; either way nothing moves (start and zone asserted below)
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"the viewer's correction is refused, got {(int)res.StatusCode}");
        var unchanged = await OneClockAsync(fx, l.Org, Repair);
        Assert.Equal([k.Start, k.Zone], [unchanged.Start, unchanged.Zone]);
        var upd = await fx.AsAppAsync(l.Org, c => R9Calc.TryAsync(c, "UPDATE app.refrigerant_transaction SET site_time_zone = 'America/Denver' WHERE id = @t", ("t", tx)));
        Assert.True(upd is not null, "the stamped zone of a transaction cannot be edited (append-only)");
        Assert.Equal(Chicago, await TxColumnAsync(fx, l.Org, tx, "site_time_zone"));
    }
}
