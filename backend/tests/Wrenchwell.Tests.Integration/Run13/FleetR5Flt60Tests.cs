using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R5, FLT-60 (offline use, server half and web late entry; PARTIAL, ruling FL24). Red in R5 (seam H6): POST /fleet/dvir has no
/// clientCapturedAt / holdCheckAsOf (PostDvir, DvirContracts.cs:48), app.pack_record has no offline_unverified / client_hold_as_of, there is no
/// records.packrecord.offline_flagged, no fleet_offline_unverified notice. The live refusal of a no-defect report on a held vehicle is built
/// as 409 fleet_dvir_vehicle_held with "Held. The vehicle is on hold: ..." (FleetDriverService.EnsureNotHeldAsync): the entry's exact sentence
/// "This vehicle is held: defect awaiting certification." is encoded as contract item 7 (the existing code kept; SA-61); the quarantine of a
/// replayed envelope is the device registry's (no route for a web replay; asserted only as "no DVIR row"). The scenario clock is the
/// application clock (IClock): capture and replay instants are F13.At of Y. Contract item 7.
/// </summary>
public sealed class FleetR5Flt60Tests(TestDatabase fx)
{
    private async Task<(F2.Dv D, R2Pack.Person Lead)> OfflineWorldAsync(string key, int staleness = 60)
    {
        var d = await F2.DvirWorldAsync(fx, "r5-60" + key);
        await SetStalenessAsync(d.Dana, staleness);
        var lead = await F2.ShopLeadAsync(fx, d.W, "LeadOff");
        return (d, lead);
    }

    [Fact] // FLT-60-AC1 (source acceptance; red: no offline flag today): capture 14:10 with holdCheckAsOf 07:00 and a 60-minute limit, replayed at 18:40 -> stored with offline_unverified true, client_hold_as_of 07:00, occurred-at 14:10, recorded at the server's 18:40; the shop lead gets fleet_offline_unverified; records.packrecord.offline_flagged names both times and the limit 60
    public async Task FLT60_AC1_GivenStaleCache_WhenReplayed_ThenStoredAndFlagged()
    {
        var (d, lead) = await OfflineWorldAsync("a1");
        await F2.MoveAsync(fx, d.W, At(3, 2, 18, 40));
        var answer = await F2.PostedAsync(d.Jamal.Client, OfflineDvir(d.T114, At(3, 2, 14, 10), At(3, 2, 7), null, d.Jamal.Pin, b => b["lateReason"] = "No signal at the yard"), "replay");
        var id = F2.IdOf(answer);
        Assert.Equal("true", (R9Calc.S(answer, "offlineUnverified") ?? string.Empty).ToLowerInvariant());
        var row = (await OfflineRowAsync(fx, d.Org, id)).Split('|');
        Assert.Equal("true", row[0]);
        Assert.NotEqual("null", row[1]);
        Assert.Equal(At(3, 2, 14, 10), await F2.OccurredAtAsync(fx, d.Org, id));
        Assert.Equal(1L, await F2.NoticesAsync(fx, d.Org, OfflineNotice, lead.Id));
        var audit = await F2.PayloadAsync(fx, d.Org, OfflineFlagged, id);
        Assert.Contains("60", audit, StringComparison.Ordinal);
        Assert.Contains(D(3, 2), audit, StringComparison.Ordinal);
    }

    [Fact] // FLT-60-AC1 control (red only on the new field): a fresh cache (holdCheckAsOf 13:40 for a 14:10 capture, limit 60) and no hold since -> stored with offline_unverified false and no flag row
    public async Task FLT60_AC1_Control_GivenFreshCache_WhenReplayed_ThenNotFlagged()
    {
        var (d, _) = await OfflineWorldAsync("a1c");
        await F2.MoveAsync(fx, d.W, At(3, 2, 14, 20));
        var id = F2.IdOf(await F2.PostedAsync(d.Jamal.Client, OfflineDvir(d.T114, At(3, 2, 14, 10), At(3, 2, 13, 40), null, d.Jamal.Pin), "fresh replay"));
        Assert.Equal("false", (await OfflineRowAsync(fx, d.Org, id)).Split('|')[0]);
        Assert.Equal(0L, await F2.AuditAboutAsync(fx, d.Org, OfflineFlagged, id));
    }

    [Fact] // FLT-60-AC2 (guard on the refusal; red on the sentence, contract 7): T-114 held since 18:12, a queued no-defect DVIR captured 19:00 with a fresh cache 18:00 replays at 21:00 -> 409 fleet_dvir_vehicle_held carrying "This vehicle is held: defect awaiting certification.", no DVIR row, the hold stays
    public async Task FLT60_AC2_GivenHeldVehicle_WhenNoDefectReplayed_Then409()
    {
        var (d, _) = await OfflineWorldAsync("a2");
        await F2.MoveAsync(fx, d.W, At(3, 2, 18, 12));
        _ = await F2.DefectReportAsync(d.Jamal, d.T114, F2.BrakeLeak);
        var before = await F2.DvirCountAsync(fx, d.Org, d.T114);
        await F2.MoveAsync(fx, d.W, At(3, 2, 21));
        var res = await F2.PostAsync(d.Jamal.Client, OfflineDvir(d.T114, At(3, 2, 19), At(3, 2, 18), null, d.Jamal.Pin, b => b["lateReason"] = "No signal at the yard"));
        await R9Calc.RefusedAsync(res, 409, F2.VehicleHeld, HeldText, "no-defect replay on a held vehicle");
        Assert.Equal(before, await F2.DvirCountAsync(fx, d.Org, d.T114));
        Assert.True(await F2.ActiveHoldsAsync(fx, d.Org, d.T114) >= 1, "the hold stays");
    }

    [Fact] // FLT-60-AC3 (red on the flag row): the AC1 envelope twice with the same X-Client-Operation-Id -> one DVIR, one records.packrecord.offline_flagged row, the second answer is the first
    public async Task FLT60_AC3_GivenSameOperationTwice_WhenReplayed_ThenOneRecordOneFlag()
    {
        var (d, _) = await OfflineWorldAsync("a3");
        await F2.MoveAsync(fx, d.W, At(3, 2, 18, 40));
        var op = Guid.NewGuid().ToString();
        var body = OfflineDvir(d.T114, At(3, 2, 14, 10), At(3, 2, 7), null, d.Jamal.Pin, b => b["lateReason"] = "No signal at the yard");
        var first = await F2.PostedAsync(d.Jamal.Client, body, "first", op);
        var again = await R9Calc.OkAsync(await F2.PostAsync(d.Jamal.Client, body, op), "replay");
        Assert.Equal(F2.IdOf(first), F2.IdOf(again));
        Assert.Equal(1L, await F2.DvirCountAsync(fx, d.Org, d.T114));
        Assert.Equal(1L, await F2.AuditAboutAsync(fx, d.Org, OfflineFlagged, F2.IdOf(first)));
    }

    [Fact] // FLT-60-AC3 concurrency (guard): the same envelope sent twice at once with one operation id stores one DVIR
    public async Task FLT60_AC3_GivenParallelSameOperation_WhenReplayed_ThenOneRecord()
    {
        var (d, _) = await OfflineWorldAsync("a3p");
        await F2.MoveAsync(fx, d.W, At(3, 2, 18, 40));
        var op = Guid.NewGuid().ToString();
        var body = OfflineDvir(d.T114, At(3, 2, 14, 10), At(3, 2, 7), null, d.Jamal.Pin, b => b["lateReason"] = "No signal at the yard");
        var other = await F2.BadgeSignInAsync(fx, d.W.X, d.Jamal.Name, d.Jamal.Id, d.Jamal.Badge, d.Jamal.Pin, d.Jamal.Device);
        var results = await Task.WhenAll(F2.PostAsync(d.Jamal.Client, body, op), F2.PostAsync(other.Client, body, op));
        Assert.Contains(results, r => r.IsSuccessStatusCode);
        Assert.Equal(1L, await F2.DvirCountAsync(fx, d.Org, d.T114));
    }

    [Fact] // FLT-60-AC4 (guard on ordering; red if the late flag needs holdCheckAsOf): a web late entry at 09:15 next day for 17:45 and a replay with occurred-at 18:05 -> the shop list orders 17:45 then 18:05, each with its recorded-at, and the web entry needs no holdCheckAsOf
    public async Task FLT60_AC4_GivenLateEntryAndReplay_WhenListed_ThenOrderedByOccurredAt()
    {
        var (d, _) = await OfflineWorldAsync("a4");
        await F2.MoveAsync(fx, d.W, At(3, 2, 18, 30));
        var replay = F2.IdOf(await F2.PostedAsync(d.Jamal.Client, OfflineDvir(d.T114, At(3, 2, 18, 5), At(3, 2, 18), null, d.Jamal.Pin), "replay 18:05"));
        await F2.MoveAsync(fx, d.W, At(3, 3, 9, 15));
        var late = F2.IdOf(await F2.PostedAsync(d.Jamal.Client, F2.DvirBody(d.T114, At(3, 2, 17, 45), null, d.Jamal.Pin, lateReason: "Forgot to file before leaving"), "web late entry"));
        var items = await R9Calc.ListAsync(d.Dana, F2.ShopListPath(d.North));
        var order = items.Select(i => R9Calc.G(i, "id")).Where(g => g == late || g == replay).ToList();
        Assert.Equal(new[] { late, replay }, order.Select(g => g!.Value).ToArray());
        Assert.All(items.Where(i => R9Calc.G(i, "id") == late || R9Calc.G(i, "id") == replay), i => Assert.False(string.IsNullOrEmpty(R9Calc.S(i, "recordedAt")), "each row shows its recorded-at"));
        Assert.Equal("false", (await OfflineRowAsync(fx, d.Org, late)).Split('|')[0]);
    }

    [Fact] // FLT-60-AC5 (guard): Bravo's driver replaying an envelope naming Alpha's T-114 -> the unknown-vehicle 404 body; nothing stored in Alpha
    public async Task FLT60_AC5_GivenBravoEnvelope_WhenReplayed_ThenUnknownVehicle()
    {
        var (d, _) = await OfflineWorldAsync("a5");
        var b = await F2.BravoFleetAsync(fx, d.W, "60a5");
        var bravoDriver = await F2.BadgeDriverAsync(fx, b, b.AdminA, "Bea", b.South, "5917");
        await F2.MoveAsync(fx, d.W, At(3, 2, 18, 40));
        await F2.SameNotFoundAsync(() => F2.PostAsync(bravoDriver.Client, OfflineDvir(Guid.CreateVersion7(), At(3, 2, 14, 10), At(3, 2, 7), null, bravoDriver.Pin)),
            () => F2.PostAsync(bravoDriver.Client, OfflineDvir(d.T114, At(3, 2, 14, 10), At(3, 2, 7), null, bravoDriver.Pin)), "Bravo replays Alpha's vehicle");
        Assert.Equal(0L, await F2.DvirCountAsync(fx, d.Org, d.T114));
    }

    [Fact] // FLT-60-AC6 (red): a request claiming offline_unverified false with holdCheckAsOf 14:00 for a 14:10 capture, while the server shows a hold placed at 13:50 -> the server ignores the claim, sets the flag true from its own hold history and audits it
    public async Task FLT60_AC6_GivenForgedClaim_WhenReceived_ThenServerComputesFlag()
    {
        var (d, _) = await OfflineWorldAsync("a6");
        await F2.MoveAsync(fx, d.W, At(3, 2, 13, 50));
        var hold = await HoldOnAsync(fx, d.W, d.T114);
        await F2.MoveAsync(fx, d.W, At(3, 2, 13, 55));
        await LiftAsync(d.Dana, hold);
        await F2.MoveAsync(fx, d.W, At(3, 2, 14, 30));
        var id = F2.IdOf(await F2.PostedAsync(d.Jamal.Client, OfflineDvir(d.T114, At(3, 2, 14, 10), At(3, 2, 13, 40), null, d.Jamal.Pin, b =>
        {
            b["offline_unverified"] = false;
            b["offlineUnverified"] = false;
        }), "forged claim"));
        Assert.Equal("true", (await OfflineRowAsync(fx, d.Org, id)).Split('|')[0]);
        Assert.Equal(1L, await F2.AuditAboutAsync(fx, d.Org, OfflineFlagged, id));
    }

    [Fact] // FLT-60 negative (guard): holdCheckAsOf that is not a date is refused 400/422 and nothing stored
    public async Task FLT60_GivenMalformedAsOf_WhenPosted_ThenRefused()
    {
        var (d, _) = await OfflineWorldAsync("neg");
        var res = await F2.PostAsync(d.Jamal.Client, OfflineDvir(d.T114, Now, null, null, d.Jamal.Pin, b => b["holdCheckAsOf"] = "yesterday-ish"));
        Assert.True((int)res.StatusCode is 400 or 422, $"malformed holdCheckAsOf: refused, got {(int)res.StatusCode}");
        Assert.Equal(0L, await F2.DvirCountAsync(fx, d.Org, d.T114));
    }
}
