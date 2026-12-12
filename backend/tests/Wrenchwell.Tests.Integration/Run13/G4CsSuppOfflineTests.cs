using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 Gate 4 CSE supplement, CS13-26 (staged, red first; not compiled, not run). POST /fleet/dvir takes holdCheckAsOf with a format check
/// only: FleetDriverService.OfflineVerdictAsync (FleetDriverService.cs:249-261 at 6bf2429a) never bounds it against the capture or the receipt,
/// so a device whose clock runs ahead (or a client that sends a later instant) stores a report made against an unknown hold as verified, with a
/// client_hold_as_of after the record existed. Set-up copied from FleetR5Flt60Tests (OfflineWorldAsync, the FLT60_AC6 hold placed and lifted).
/// The test accepts either fix the Orchestrator rules: a 422 naming holdCheckAsOf with nothing stored, or a stored report flagged unverified.
/// </summary>
public sealed class G4CsSuppOfflineTests(TestDatabase fx)
{
    private async Task<F2.Dv> WorldAsync(string key)
    {
        var d = await F2.DvirWorldAsync(fx, "g4s-26" + key);
        await SetStalenessAsync(d.Dana, 60);
        return d;
    }

    [Fact] // CS13-26 (red): a hold placed 13:50 and lifted 13:55; a DVIR captured 14:10 sends holdCheckAsOf 23:00 (after the capture and the 14:30 receipt) -> refused 422, or stored with offline_unverified true and its offline_flagged row
    public async Task CS13_26_GivenAsOfAfterReceipt_WhenPosted_ThenRefusedOrFlagged()
    {
        var d = await WorldAsync("a");
        await F2.MoveAsync(fx, d.W, At(3, 2, 13, 50));
        var hold = await HoldOnAsync(fx, d.W, d.T114);
        await F2.MoveAsync(fx, d.W, At(3, 2, 13, 55));
        await LiftAsync(d.Dana, hold);
        await F2.MoveAsync(fx, d.W, At(3, 2, 14, 30));
        var res = await F2.PostAsync(d.Jamal.Client, OfflineDvir(d.T114, At(3, 2, 14, 10), At(3, 2, 23), null, d.Jamal.Pin));
        if ((int)res.StatusCode == 422)
        {
            Assert.Contains("holdCheckAsOf", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.Equal(0L, await F2.DvirCountAsync(fx, d.Org, d.T114));
            return;
        }

        var id = F2.IdOf(await R9Calc.OkAsync(res, "a later holdCheckAsOf"));
        Assert.Equal("true", (await OfflineRowAsync(fx, d.Org, id)).Split('|')[0]);
        Assert.Equal(1L, await F2.AuditAboutAsync(fx, d.Org, OfflineFlagged, id));
    }

    [Fact] // CS13-26 control (green today, must stay green): the same world with holdCheckAsOf 14:00 (before the capture) -> flagged by the 13:50 hold, as FLT60_AC6
    public async Task CS13_26_NC_GivenAsOfBeforeCapture_WhenPosted_ThenFlagged()
    {
        var d = await WorldAsync("nc");
        await F2.MoveAsync(fx, d.W, At(3, 2, 13, 50));
        var hold = await HoldOnAsync(fx, d.W, d.T114);
        await F2.MoveAsync(fx, d.W, At(3, 2, 13, 55));
        await LiftAsync(d.Dana, hold);
        await F2.MoveAsync(fx, d.W, At(3, 2, 14, 30));
        var id = F2.IdOf(await F2.PostedAsync(d.Jamal.Client, OfflineDvir(d.T114, At(3, 2, 14, 10), At(3, 2, 13, 40), null, d.Jamal.Pin), "as-of before capture"));
        Assert.Equal("true", (await OfflineRowAsync(fx, d.Org, id)).Split('|')[0]);
    }
}
