using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;
using G = Wrenchwell.Tests.Integration.Run15.R15g;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-11 (Run 15 final review C4; spec R4 4 FX16-11; OR37-2, OR37-3): the send-out's expectedBack range check runs only when the
/// request starts an episode (after SetByCheckAsync, when set.Started); vendor and note checks stay first. A retry for an instrument already at the
/// vendor answers the open episode as it is (200, started false, the stored vendor and date) whatever date was typed, even after the stored date
/// has passed; a bad date on a NEW send-out is still 422 on expectedBack and the request rolls back (no status event, no sent_out row, the
/// instrument still in service). World: R15e (Alpha at 2027-03-02 09:00 America/Chicago, Plant 1 food pack on, so the calibration profile
/// applies); the entry's TQ-7 / TQ-8 / TQ-9 and "Acme Cal" are used as tags and vendor; the entry's April dates are moved to the world's March
/// (2027-03-02 send-out, expectedBack 2027-03-10, site date pinned at 2027-03-12). Red first: AC1 (422 today) and the sequential leg of AC3.
/// AC2 and AC4 are pins.
/// </summary>
public sealed class Run16RoundR4SendOutTests(TestDatabase fx)
{
    private const string Vendor = "Acme Cal";

    private static Task<HttpResponseMessage> SendOutAsync(ApiClient c, Guid asset, string? vendor, string? expectedBack, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{G.Calibration}/instruments/{asset}/send-out",
            new Dictionary<string, object?> { ["vendor"] = vendor, ["expectedBack"] = expectedBack, ["note"] = null }, op);

    /// <summary>Every audit row naming the asset (entity id or payload), any action.</summary>
    private Task<long> AuditRowsOfAsync(Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @a OR new_value::text LIKE '%' || @t || '%'", ("a", asset), ("t", asset.ToString()));

    /// <summary>Every status event of the asset (any status).</summary>
    private Task<long> StatusEventsAsync(Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @a", ("a", asset));

    private static string? Started(JsonObject o) => R9Calc.S(o, "started");

    [Fact] // FX16-11-AC1 (red first: 422 today): TQ-7 sent to Acme Cal on 2027-03-02 with expectedBack 2027-03-10; at the site date 2027-03-12 the same send-out is retried: 200, started false, the stored vendor and date, the same status event, no new event and no new audit row
    public async Task FX16_11_AC1_GivenAtVendorPastExpectedDate_WhenRetried_Then200StoredEpisode()
    {
        var w = await E.WorldAsync(fx, "r16-r4-so1"); // 2027-03-02 09:00 at Plant 1
        var tq7 = await F6.InstrumentAsync(fx, w, "TQ-7", name: "Torque tester");
        var first = await R9Calc.OkAsync(await SendOutAsync(w.Priya, tq7.Id, Vendor, "2027-03-10"), "send TQ-7 to Acme Cal");
        Assert.Equal("true", Started(first));
        var events = await StatusEventsAsync(w.Org, tq7.Id);
        var audits = await AuditRowsOfAsync(w.Org, tq7.Id);

        Now = E.At(3, 12, 9); // site date 2027-03-12: the stored expected date has passed
        var again = await R9Calc.OkAsync(await SendOutAsync(w.Priya, tq7.Id, Vendor, "2027-03-10"), "the same send-out retried after the expected date");
        Assert.Equal("false", Started(again));
        Assert.Equal(Vendor, R9Calc.S(again, "vendor"));
        Assert.Equal("2027-03-10", R9Calc.S(again, "expectedBack"));
        Assert.Equal("at_vendor", R9Calc.S(again, "reasonKey"));
        Assert.Equal(R9Calc.S(first, "statusEventId"), R9Calc.S(again, "statusEventId"));
        Assert.Equal(events, await StatusEventsAsync(w.Org, tq7.Id));
        Assert.Equal(audits, await AuditRowsOfAsync(w.Org, tq7.Id));
        Assert.Equal(1L, await G.AuditNamingAsync(fx, w.Org, G.SentOut, tq7.Id));
        Assert.Equal("out_of_service", await F6.AssetStatusAsync(fx, w.Org, tq7.Id));
    }

    [Fact] // FX16-11-AC1 (red first): a retry typing a date past the two-year bound, or yesterday, is answered with the stored episode too (the typed date is ignored, OR37-2); a retry with a bad vendor is still 422 on vendor (vendor and note checks stay first)
    public async Task FX16_11_AC1_GivenAtVendor_WhenRetriedWithAnyDate_ThenStoredEpisodeButVendorStillChecked()
    {
        var w = await E.WorldAsync(fx, "r16-r4-so1b");
        var tq7 = await F6.InstrumentAsync(fx, w, "TQ-7", name: "Torque tester");
        await R9Calc.OkAsync(await SendOutAsync(w.Priya, tq7.Id, Vendor, "2027-03-10"), "send TQ-7 to Acme Cal");
        Now = E.At(3, 12, 9);
        var far = await R9Calc.OkAsync(await SendOutAsync(w.Priya, tq7.Id, Vendor, "2031-01-01"), "a retry typing a date past two years");
        Assert.Equal("false", Started(far));
        Assert.Equal("2027-03-10", R9Calc.S(far, "expectedBack"));
        var past = await R9Calc.OkAsync(await SendOutAsync(w.Priya, tq7.Id, "Summit Metrology", "2027-03-11"), "a retry typing yesterday and another vendor");
        Assert.Equal("false", Started(past));
        Assert.Equal(Vendor, R9Calc.S(past, "vendor"));
        await R9Calc.RefusedAsync(await SendOutAsync(w.Priya, tq7.Id, "A", "2027-03-10"), 422, null, "vendor", "a retry with a one-character vendor");
        Assert.Equal(1L, await G.AuditNamingAsync(fx, w.Org, G.SentOut, tq7.Id));
        Assert.Single(await F6.OosEventsAsync(fx, w.Org, tq7.Id));
    }

    [Fact] // FX16-11-AC2 (negative, pin plus "nothing left"): TQ-8 in service at the site date 2027-03-12; a send-out with expectedBack 2027-03-01 is 422 on expectedBack; TQ-8 still in service, no status event, no sent_out row, no audit row naming it; a valid send-out afterwards starts the episode (control)
    public async Task FX16_11_AC2_GivenNewSendOutWithPastDate_WhenSent_Then422AndNothingLeft()
    {
        var w = await E.WorldAsync(fx, "r16-r4-so2");
        var tq8 = await F6.InstrumentAsync(fx, w, "TQ-8", name: "Torque tester");
        Now = E.At(3, 12, 9);
        var events = await StatusEventsAsync(w.Org, tq8.Id);
        var audits = await AuditRowsOfAsync(w.Org, tq8.Id);

        await R9Calc.RefusedAsync(await SendOutAsync(w.Priya, tq8.Id, Vendor, "2027-03-01"), 422, null, "expectedBack", "a new send-out expected back before today");
        await R9Calc.RefusedAsync(await SendOutAsync(w.Priya, tq8.Id, Vendor, "2029-03-13"), 422, null, "expectedBack", "a new send-out expected back past two years");
        Assert.Equal("in_service", await F6.AssetStatusAsync(fx, w.Org, tq8.Id));
        Assert.Equal(events, await StatusEventsAsync(w.Org, tq8.Id));
        Assert.Empty(await F6.OosEventsAsync(fx, w.Org, tq8.Id));
        Assert.Equal(0L, await G.AuditNamingAsync(fx, w.Org, G.SentOut, tq8.Id));
        Assert.Equal(audits, await AuditRowsOfAsync(w.Org, tq8.Id));

        var ok = await R9Calc.OkAsync(await SendOutAsync(w.Priya, tq8.Id, Vendor, "2027-03-20"), "control: a valid send-out");
        Assert.Equal("true", Started(ok));
        Assert.Equal("out_of_service", await F6.AssetStatusAsync(fx, w.Org, tq8.Id));
    }

    [Fact] // FX16-11-AC3 (concurrency, pin): two devices send TQ-9 out at once with different valid dates: exactly one episode starts (one status event, one sent_out row), the other answers the open episode as it is (200, started false, the winner's date)
    public async Task FX16_11_AC3_GivenTwoSendOutsAtOnce_WhenBothRun_ThenOneEpisode()
    {
        var w = await E.WorldAsync(fx, "r16-r4-so3");
        var tq9 = await F6.InstrumentAsync(fx, w, "TQ-9", name: "Torque tester");
        var (a, b) = await F6.TogetherAsync(() => SendOutAsync(w.Priya, tq9.Id, Vendor, "2027-03-20"), () => SendOutAsync(w.Dana, tq9.Id, Vendor, "2027-04-15"));
        var ra = await R9Calc.OkAsync(a, "device A");
        var rb = await R9Calc.OkAsync(b, "device B");
        Assert.Equal(1, new[] { Started(ra), Started(rb) }.Count(s => s == "true"));
        Assert.Equal(R9Calc.S(ra, "statusEventId"), R9Calc.S(rb, "statusEventId"));
        Assert.Equal(R9Calc.S(ra, "expectedBack"), R9Calc.S(rb, "expectedBack"));
        Assert.Single(await F6.OosEventsAsync(fx, w.Org, tq9.Id));
        Assert.Equal(1L, await G.AuditNamingAsync(fx, w.Org, G.SentOut, tq9.Id));
    }

    [Fact] // FX16-11-AC3 (concurrency with a past date on one device; red first on the sequential leg): one valid and one past-dated send-out at once: one episode, the valid one answers 200; the past-dated one answers 200 started false when it lost, or 422 when it took the lock first and rolled back (then the valid one started); afterwards the past-dated retry on the open episode is 200 started false, never 422
    public async Task FX16_11_AC3_GivenPastDateOnLoser_WhenRacing_ThenLoserAnswersEpisode()
    {
        var w = await E.WorldAsync(fx, "r16-r4-so3p");
        var tq9 = await F6.InstrumentAsync(fx, w, "TQ-9", name: "Torque tester");
        var (valid, past) = await F6.TogetherAsync(() => SendOutAsync(w.Priya, tq9.Id, Vendor, "2027-03-20"), () => SendOutAsync(w.Dana, tq9.Id, Vendor, "2027-03-01"));
        var rv = await R9Calc.OkAsync(valid, "the valid send-out");
        if (past.IsSuccessStatusCode)
        {
            var rp = await R9Calc.OkAsync(past, "the past-dated loser");
            Assert.Equal("false", Started(rp));
            Assert.Equal("true", Started(rv));
            Assert.Equal("2027-03-20", R9Calc.S(rp, "expectedBack"));
        }
        else
        {
            await R9Calc.RefusedAsync(past, 422, null, "expectedBack", "the past-dated send-out took the lock first and rolled back");
            Assert.Equal("true", Started(rv));
        }

        Assert.Single(await F6.OosEventsAsync(fx, w.Org, tq9.Id));
        Assert.Equal(1L, await G.AuditNamingAsync(fx, w.Org, G.SentOut, tq9.Id));

        var retry = await R9Calc.OkAsync(await SendOutAsync(w.Dana, tq9.Id, Vendor, "2027-03-01"), "the past-dated device retries on the open episode");
        Assert.Equal("false", Started(retry));
        Assert.Equal("2027-03-20", R9Calc.S(retry, "expectedBack"));
        Assert.Equal(1L, await G.AuditNamingAsync(fx, w.Org, G.SentOut, tq9.Id));
    }

    [Fact] // FX16-11-AC4 (isolation, pin): Nadia (Bravo) sends Alpha's TQ-7 out (also with a past date): the unknown-id 404 body; nothing written in Alpha or Bravo; control: Priya sends it out (200)
    public async Task FX16_11_AC4_GivenBravo_WhenSendingAlphaInstrumentOut_Then404NothingWritten()
    {
        var w = await E.WorldAsync(fx, "r16-r4-so4");
        var tq7 = await F6.InstrumentAsync(fx, w, "TQ-7", name: "Torque tester");
        var b = await E.BravoAsync(fx, "r16-r4-so4");
        var audits = await AuditRowsOfAsync(w.Org, tq7.Id);
        await E.SameNotFoundAsync(() => SendOutAsync(b.Priya, Guid.CreateVersion7(), Vendor, "2027-03-10"), () => SendOutAsync(b.Priya, tq7.Id, Vendor, "2027-03-10"), "Nadia sends TQ-7 out");
        await E.SameNotFoundAsync(() => SendOutAsync(b.Priya, Guid.CreateVersion7(), Vendor, "2027-03-01"), () => SendOutAsync(b.Priya, tq7.Id, Vendor, "2027-03-01"),
            "Nadia sends TQ-7 out with a past date");
        Assert.Equal("in_service", await F6.AssetStatusAsync(fx, w.Org, tq7.Id));
        Assert.Empty(await F6.OosEventsAsync(fx, w.Org, tq7.Id));
        Assert.Equal(audits, await AuditRowsOfAsync(w.Org, tq7.Id));
        Assert.Equal(0L, await G.AuditAsync(fx, b.Org, G.SentOut));
        await R9Calc.OkAsync(await SendOutAsync(w.Priya, tq7.Id, Vendor, "2027-03-10"), "control: Priya sends TQ-7 out");
    }
}
