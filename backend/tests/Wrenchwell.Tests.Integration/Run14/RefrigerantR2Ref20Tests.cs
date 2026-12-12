using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R2, REF-20 (red first, PARTIAL): leak_rate_rolling v1 runs stored by the post for a site whose method is rolling_average: the 6 + 8 +
/// 7 case with its prior_run_ids, the 365-day boundary by site-local dates across a DST change and the content flag, the R2 default of
/// IFollowUpTestDateSource (null: the whole window), same-day sums with an exempt prior, unknown and equal-to-limit, reversal dropping an
/// addition from later sums via the recompute job, replay x5, the lock, isolation and an API key refused. Commercial refrigeration, limit 20.
/// </summary>
public sealed class RefrigerantR2Ref20Tests(TestDatabase fx)
{
    private Task<LW> RollingAsync(string key, string? charge = "100.000") => LeakWorldAsync(fx, key, method: "rolling_average", category: Commercial, charge: charge);

    private static async Task<string[]> RunOfAsync(TestDatabase fx, LW l, Guid tx, Guid? appliance = null) => await OneCurrentAsync(fx, l.Org, appliance ?? l.A, tx, Rolling);

    [Fact] // REF-20-AC1: 6 lb 300 days before, 8 lb 100 days before, 7 lb now: 21.0000 lb, 3 included, 21.00, exact 21.000000000000, exceeds, event once, prior_run_ids the two earlier runs
    public async Task REF20_AC1_GivenSixEightSeven_WhenPosted_ThenTwentyOneExceeds()
    {
        var l = await RollingAsync("20a1");
        var x = D(400);
        var p1 = TxId(await AddOkAsync(l, x.AddDays(-300), "6.0000"));
        var p2 = TxId(await AddOkAsync(l, x.AddDays(-100), "8.0000"));
        var tx = TxId(await AddOkAsync(l, x, "7.0000"));
        var run = await RunOfAsync(fx, l, tx);
        Assert.Equal(["exceeds", "21.00", "1"], [run[2], run[4], run[5]]);
        var r = await ResultsAsync(fx, l.Org, Guid.Parse(run[8]));
        Assert.Equal("21.0000", R9Calc.S(r, "added_total_pounds"));
        Assert.Equal("3", R9Calc.S(r, "included_count"));
        Assert.Equal("21.000000000000", R9Calc.S(r, "rate_percent_exact"));
        Assert.Equal(1L, await EmittedAsync(fx, l.Org, Guid.Parse(run[8])));
        var priors = await fx.AsAppAsync(l.Org, c => Sql.RowsAsync(c, "SELECT p::text FROM app.calc_run r, unnest(r.prior_run_ids) p WHERE r.id = @r", ("r", Guid.Parse(run[8]))));
        Assert.Equal(new[] { (await RunOfAsync(fx, l, p1))[8], (await RunOfAsync(fx, l, p2))[8] }.OrderBy(s => s), priors.OrderBy(s => s));
    }

    [Fact] // REF-20-AC2: 1 lb on each of 366, 365 and 364 days before a March addition (DST in between): 2.0000 lb and 2.00 with the boundary flag false; a later set version with the flag true gives the same history 3.0000 and 3.00
    public async Task REF20_AC2_GivenBoundaryDaysAcrossDst_WhenPosted_ThenFlagDecides()
    {
        var l = await RollingAsync("20a2");
        var b = await LeakApplianceAsync(fx, l.W, "WALKIN-9 circuit 1", category: Commercial);
        var a1 = Date(3, 16, 1);
        var a2 = a1.AddDays(1);
        foreach (var back in new[] { 366, 365, 364 })
        {
            await AddOkAsync(l, a1.AddDays(-back), "1.0000");
            await AddOkAsync(l, a2.AddDays(-back), "1.0000", appliance: b);
        }

        var tx = TxId(await AddOkAsync(l, a1, "1.0000"));
        Assert.Equal("2.00", (await RunOfAsync(fx, l, tx))[4]);
        Assert.Equal("2.0000", R9Calc.S(await ResultsAsync(fx, l.Org, Guid.Parse((await RunOfAsync(fx, l, tx))[8])), "added_total_pounds"));
        Now = T(a1, 12);
        await NewSetVersionAsync(l.W, SetCode("84_106", Commercial, "rolling"), a2, ("window_includes_boundary_day", "true"));
        var tx2 = TxId(await AddOkAsync(l, a2, "1.0000", appliance: b));
        Assert.Equal("3.00", (await RunOfAsync(fx, l, tx2, b))[4]);
    }

    [Fact] // REF-20-AC3: with the R2 IFollowUpTestDateSource (null) the whole window applies: 5 + 4 + 3 + 2 = 14.00; window_start is stored
    public async Task REF20_AC3_GivenNoFollowUpTest_WhenPosted_ThenWholeWindow()
    {
        var l = await RollingAsync("20a3");
        await AddOkAsync(l, D(13), "5.0000");
        await AddOkAsync(l, D(39), "4.0000");
        await AddOkAsync(l, D(49), "3.0000");
        var tx = TxId(await AddOkAsync(l, D(77), "2.0000"));
        var run = await RunOfAsync(fx, l, tx);
        Assert.Equal("14.00", run[4]);
        var r = await ResultsAsync(fx, l.Org, Guid.Parse(run[8]));
        Assert.False(string.IsNullOrEmpty(R9Calc.S(r, "window_start")), "window_start is stored");
        Assert.True(string.IsNullOrEmpty(R9Calc.S(await InputsAsync(fx, l.Org, Guid.Parse(run[8])), "window_start_override")), "no override in R2 (the port returns null)");
    }

    [Fact] // REF-20-AC5: an exempt 30 lb, then 5 lb at 08:00 and 4 lb at 15:00 on one day: the second run is not needs_review and sums 39.0000 (39.00) with the default flag
    public async Task REF20_AC5_GivenSameDayAndExemptPrior_WhenPosted_ThenSumNotReview()
    {
        var l = await RollingAsync("20a5");
        await AddOkAsync(l, D(30), "30.0000", "new_installation", "Initial charge after install");
        await AddOkAsync(l, D(150), "5.0000", hour: 8);
        var tx = TxId(await AddOkAsync(l, D(150), "4.0000", hour: 15));
        var run = await RunOfAsync(fx, l, tx);
        Assert.NotEqual("needs_review", run[2]);
        Assert.Equal("39.00", run[4]);
    }

    [Fact] // REF-20-AC6: no full charge gives unknown / full_charge_missing with no rate and no event; exactly 20.0000 lb on 100.000 at limit 20 is does_not_exceed (flag 0) at 20.00
    public async Task REF20_AC6_GivenUnknownAndEqual_WhenPosted_ThenUnknownAndNotOver()
    {
        var l = await RollingAsync("20a6", charge: null);
        var tx = TxId(await AddOkAsync(l, D(30), "3.0000"));
        var unknown = await RunOfAsync(fx, l, tx);
        Assert.Equal(["unknown", "full_charge_missing", "-", "-"], unknown[2..6]);
        Assert.Equal(0L, await EmittedAsync(fx, l.Org, Guid.Parse(unknown[8])));
        var b = await LeakApplianceAsync(fx, l.W, "WALKIN-10 circuit 1", category: Commercial);
        var tx2 = TxId(await AddOkAsync(l, D(30), "20.0000", appliance: b));
        var equal = await RunOfAsync(fx, l, tx2, b);
        Assert.Equal(["does_not_exceed", "20.00", "0"], [equal[2], equal[4], equal[5]]);
    }

    [Fact] // REF-20-AC7: 5, 4 and 3 lb (5.00, 9.00, 12.00); reversing the first ("Wrong appliance") supersedes its run with voided_by_reversal and, after the recompute job, the later runs are 4.00 and 7.00 with the old runs readable
    public async Task REF20_AC7_GivenReversal_WhenRecomputed_ThenDroppedFromLaterSums()
    {
        var l = await RollingAsync("20a7");
        var t1 = TxId(await AddOkAsync(l, D(10), "5.0000"));
        var t2 = TxId(await AddOkAsync(l, D(41), "4.0000"));
        var t3 = TxId(await AddOkAsync(l, D(69), "3.0000"));
        Assert.Equal(["5.00", "9.00", "12.00"], new[] { (await RunOfAsync(fx, l, t1))[4], (await RunOfAsync(fx, l, t2))[4], (await RunOfAsync(fx, l, t3))[4] });
        var old3 = (await RunOfAsync(fx, l, t3))[8];
        Now = T(D(70), 9);
        Is(await ReverseAsync(l.Dana, t1, "Wrong appliance"), HttpStatusCode.Created, "reverse the first row");
        Assert.Equal(["not_required", "voided_by_reversal"], (await RunOfAsync(fx, l, t1))[2..4]);
        await RecomputeAsync(l.Org);
        Assert.Equal("4.00", (await RunOfAsync(fx, l, t2))[4]);
        Assert.Equal("7.00", (await RunOfAsync(fx, l, t3))[4]);
        Assert.Contains(await RunsAsync(fx, l.Org, l.A), r => Cells(r)[8] == old3 && Cells(r)[6] == "false");
    }

    [Fact] // REF-20-AC8: K9 five times gives one row and one run; two additions at once both stored in occurred-at order, the later one summing both; Bravo's read is the unknown-id 404; an API key's post is refused with an audited refusal
    public async Task REF20_AC8_GivenReplayRaceBravoKey_WhenPosted_ThenOneOrdered404Refused()
    {
        var l = await RollingAsync("20a8");
        var op = Guid.NewGuid().ToString();
        var body = AddBody(l.A, l.Type, "3.0000", T(D(30)));
        var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body, op), "K9"));
        for (var i = 0; i < 4; i++) Is(await PostAsync(l.Dana, body, op), HttpStatusCode.OK, "a K9 replay");
        Assert.Equal(1L, await RunCountAsync(fx, l.Org, l.A));
        var tomas = await TomasAsync(fx, l.W);
        Now = T(D(40), 10, 5);
        var race = await Task.WhenAll(PostAsync(l.Dana, AddBody(l.A, l.Type, "2.0000", T(D(40)))), PostAsync(tomas.Client, AddBody(l.A, l.Type, "1.0000", T(D(40), 10, 1))));
        Assert.All(race, r => Is(r, HttpStatusCode.Created, "a racing post"));
        await RecomputeAsync(l.Org); // QA fix after r2_int1: the racing posts commit in either order; the later-occurring run is restated by the recompute job (PEN-09)
        var rates = new List<string>();
        foreach (var r in race) rates.Add((await RunOfAsync(fx, l, TxId(await R9Calc.OkAsync(r, "race"))))[4]);
        Assert.Contains("6.00", rates); // the later one (10:01) sums 3 + 2 + 1
        var bravo = await BravoAsync(fx, "20a8");
        await SameNotFoundAsync(() => CalcReadAsync(bravo.AdminA, Guid.CreateVersion7()), () => CalcReadAsync(bravo.AdminA, tx), "Bravo reads the calculation");
        var key = await KeyClientAsync(fx, l.W, "refrigerant.view", "refrigerant.create", "calculations.create");
        var seq = await R12Rec.SeqAsync(fx, l.Org);
        var runs = await RunCountAsync(fx, l.Org, l.A); // QA fix after r2_int1: the recompute added a superseding run; the key's post must add none
        await R9Calc.RefusedAsync(await KeySendAsync(key, HttpMethod.Post, Transactions, AddBody(l.A, l.Type, "1.0000", T(D(40)))), 403, PersonOnly, null, "an API key posts");
        Assert.Contains(await R12Rec.AuditSinceAsync(fx, l.Org, seq), r => r.StartsWith(RegulatedRefused + "|", StringComparison.Ordinal));
        Assert.Equal(runs, await RunCountAsync(fx, l.Org, l.A));
    }

    [Fact] // REF-20-AC8 NC1/NC2: Dana posts (201) and reads her calculation (200)
    public async Task NC2_REF20_AC8_GivenOwnAppliance_WhenPostedAndRead_ThenServed()
    {
        var l = await RollingAsync("20a8n");
        var res = await PostAtAsync(l.Dana, AddBody(l.A, l.Type, "3.0000", T(D(30))));
        Is(res, HttpStatusCode.Created, "NC2");
        await R9Calc.OkAsync(await CalcReadAsync(l.Dana, TxId(await R9Calc.OkAsync(res, "posted"))), "NC1");
    }
}
