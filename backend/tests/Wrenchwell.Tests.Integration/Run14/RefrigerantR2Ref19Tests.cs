using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R2, REF-19 (red first, PARTIAL): leak_rate_annualized v1 runs stored by the post for a site whose method is annualizing (the
/// LeakRateObserver in the post's unit, series appliance:&lt;id&gt;, inputs from the attributes as of the service date): the 60-day and capped
/// cases, first use, same day and the person-confirmed service event, the exempt prior, back-dated restatement, unknown result states, one
/// method per site, replay x5, the lock, isolation and non-person refusal. The arithmetic itself is pinned by the unit tests.
/// </summary>
public sealed class RefrigerantR2Ref19Tests(TestDatabase fx)
{
    private static async Task<string[]> RunOfAsync(TestDatabase fx, LW l, Guid tx) => await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized);

    [Fact] // REF-19-AC1: 3 lb, then 15 lb sixty days later on 100.000 lb: step1 0.150000000000, step2 0.164383561644, step4 91.250000000000, 91.25, 60 days, exceeds with the event once
    public async Task REF19_AC1_GivenSixtyDays_WhenPosted_ThenNinetyOnePointTwoFive()
    {
        var l = await LeakWorldAsync(fx, "19a1");
        await AddOkAsync(l, D(0), "3.0000");
        var tx = TxId(await AddOkAsync(l, D(60), "15.0000"));
        var run = await RunOfAsync(fx, l, tx);
        Assert.Equal(["exceeds", "91.25", "1"], [run[2], run[4], run[5]]);
        var r = await ResultsAsync(fx, l.Org, Guid.Parse(run[8]));
        Assert.Equal("0.150000000000", R9Calc.S(r, "step1_ratio"));
        Assert.Equal("0.164383561644", R9Calc.S(r, "step2_year_fraction"));
        Assert.Equal("91.250000000000", R9Calc.S(r, "step4_percent"));
        Assert.Equal("60", R9Calc.S(r, "days_used"));
        Assert.Equal(1L, await EmittedAsync(fx, l.Org, Guid.Parse(run[8])));
    }

    [Fact] // REF-19-AC2: 400 days since the last addition: days_since 400, days_used 365, 10.00, exact 10.000000000000, does_not_exceed (equal to 10)
    public async Task REF19_AC2_GivenFourHundredDays_WhenPosted_ThenCappedDoesNotExceed()
    {
        var l = await LeakWorldAsync(fx, "19a2");
        await AddOkAsync(l, D(1), "3.0000");
        var tx = TxId(await AddOkAsync(l, D(401), "10.0000"));
        var run = await RunOfAsync(fx, l, tx);
        Assert.Equal(["does_not_exceed", "10.00", "0"], [run[2], run[4], run[5]]);
        var r = await ResultsAsync(fx, l.Org, Guid.Parse(run[8]));
        Assert.Equal("400", R9Calc.S(r, "days_since_last_addition"));
        Assert.Equal("365", R9Calc.S(r, "days_used"));
        Assert.Equal("10.000000000000", R9Calc.S(r, "rate_percent_exact"));
    }

    [Fact] // REF-19-AC3: first use (no earlier addition): days_used 365, 6.00, does_not_exceed; the post answer's calculation names the state and the rate
    public async Task REF19_AC3_GivenFirstUse_WhenPosted_ThenYear()
    {
        var l = await LeakWorldAsync(fx, "19a3");
        var answer = await AddOkAsync(l, D(128), "6.0000");
        var run = await RunOfAsync(fx, l, TxId(answer));
        Assert.Equal(["does_not_exceed", "6.00"], [run[2], run[4]]);
        Assert.Equal("365", R9Calc.S(await ResultsAsync(fx, l.Org, Guid.Parse(run[8])), "days_used"));
        var calc = CalcOf(answer);
        Assert.True(calc is not null, "the post answer carries calculation {state, stateReason, ratePercent, runId}: " + answer.ToJsonString());
        Assert.Equal("does_not_exceed", R9Calc.S(calc, "state"));
        Assert.Equal("6.00", R9Calc.S(calc, "ratePercent"));
        Assert.Equal(run[8], R9Calc.S(calc, "runId"));
    }

    [Fact] // REF-19-AC4: a second addition on the same day is needs_review / same_day_addition with no rate and no event; corrected with serviceEventRef naming the first row it carries 9.0000 lb, 60 days, 54.75, exceeds; the first row's run stays 30.42
    public async Task REF19_AC4_GivenSameDay_WhenGroupedByCorrection_ThenCombinedRate()
    {
        var l = await LeakWorldAsync(fx, "19a4");
        await AddOkAsync(l, D(0), "3.0000");
        var first = TxId(await AddOkAsync(l, D(60), "5.0000", hour: 8));
        var second = TxId(await AddOkAsync(l, D(60), "4.0000", hour: 15));
        var firstRun = await RunOfAsync(fx, l, first);
        Assert.Equal("30.42", firstRun[4]);
        Assert.Equal(["needs_review", "same_day_addition", "-", "-"], (await RunOfAsync(fx, l, second))[2..6]);
        Now = T(D(60), 16);
        Is(await CorrectAsync(l.Dana, second, "Same leak, top-off after lunch", NewEntry(l.A, l.Type, "4.0000", T(D(60), 15), serviceEventRef: first.ToString(), lateReason: null)),
            HttpStatusCode.Created, "group the second addition");
        var fresh = await CorrectionOfAsync(fx, l.Org, second);
        var run = await RunOfAsync(fx, l, fresh);
        Assert.Equal(["exceeds", "54.75"], [run[2], run[4]]);
        var r = await ResultsAsync(fx, l.Org, Guid.Parse(run[8]));
        Assert.Equal("9.0000", R9Calc.S(r, "added_total_pounds"));
        Assert.Equal("60", R9Calc.S(r, "days_used"));
        Assert.Equal(firstRun[8], (await RunOfAsync(fx, l, first))[8]);
    }

    [Fact] // REF-19-AC5: leak 4 lb, new_installation 20 lb (exempt) 120 days later, leak 3 lb 30 days after it: days_used 30, 36.50, the run names its parameter set and version
    public async Task REF19_AC5_GivenExemptPrior_WhenPosted_ThenDayCountReset()
    {
        var l = await LeakWorldAsync(fx, "19a5");
        await AddOkAsync(l, D(0), "4.0000");
        await AddOkAsync(l, D(120), "20.0000", "new_installation", "Initial charge after the new evaporator");
        var tx = TxId(await AddOkAsync(l, D(150), "3.0000"));
        var run = await RunOfAsync(fx, l, tx);
        Assert.Equal("36.50", run[4]);
        Assert.Equal("30", R9Calc.S(await ResultsAsync(fx, l.Org, Guid.Parse(run[8])), "days_used"));
        var read = await R9Calc.OkAsync(await CalcReadAsync(l.Dana, tx), "the calculation read");
        Assert.Equal(SetCode("84_106", Comfort, "annualizing"), R9Calc.S(read, "parameterSetCode"));
        Assert.False(string.IsNullOrEmpty(R9Calc.S(read, "parameterSetVersion")), "the read names the set version");
    }

    [Fact] // REF-19-AC6: 5 lb (first use, 5.00), 4 lb 28 days later (52.14), then a late 6 lb dated 14 days after the first (156.43): after the recompute job the 28-day run is superseded by 14 days and 104.29, the first run unchanged
    public async Task REF19_AC6_GivenBackDatedEntry_WhenRecomputed_ThenLaterRunRestated()
    {
        var l = await LeakWorldAsync(fx, "19a6");
        var t1 = TxId(await AddOkAsync(l, D(30), "5.0000"));
        var t2 = TxId(await AddOkAsync(l, D(58), "4.0000"));
        var run1 = await RunOfAsync(fx, l, t1);
        var run2 = await RunOfAsync(fx, l, t2);
        Assert.Equal(["5.00", "52.14"], [run1[4], run2[4]]);
        Now = T(D(59), 9);
        var late = TxId(await R12Rec.CreatedAsync(await PostAsync(l.Dana, AddBody(l.A, l.Type, "6.0000", T(D(44)), lateReason: "Paper log from the night shift")), "the late entry"));
        Assert.Equal("156.43", (await RunOfAsync(fx, l, late))[4]);
        await RecomputeAsync(l.Org);
        var restated = await RunOfAsync(fx, l, t2);
        Assert.NotEqual(run2[8], restated[8]);
        Assert.Equal("104.29", restated[4]);
        Assert.Equal("14", R9Calc.S(await ResultsAsync(fx, l.Org, Guid.Parse(restated[8])), "days_used"));
        Assert.Equal(run1[8], (await RunOfAsync(fx, l, t1))[8]);
        Assert.Contains(await RunsAsync(fx, l.Org, l.A), r => Cells(r)[8] == run2[8] && Cells(r)[6] == "false");
    }

    [Fact] // REF-19-AC7: no charge, no category, rule set undetermined and a set with no limit loaded (refrigerated transport) each save the row and store unknown with full_charge_missing, category_missing, rule_set_missing, limit_not_loaded; no rate, no event
    public async Task REF19_AC7_GivenMissingInputs_WhenPosted_ThenUnknownStates()
    {
        var l = await LeakWorldAsync(fx, "19a7", charge: null,
            approve: [SetCode("84_106", Comfort, "annualizing"), SetCode("84_106", "refrigerated_transport", "annualizing"), "refrigerant.undetermined.annualizing"]);
        var noCat = await LeakApplianceAsync(fx, l.W, "WALKIN-7 circuit 1", category: null);
        var undetermined = await LeakApplianceAsync(fx, l.W, "WALKIN-8 circuit 1", ruleSet: "undetermined");
        var noLimit = await LeakApplianceAsync(fx, l.W, "TRUCK-2 circuit 1", category: "refrigerated_transport");
        foreach (var (a, reason) in new[] { (l.A, "full_charge_missing"), (noCat, "category_missing"), (undetermined, "rule_set_missing"), (noLimit, "limit_not_loaded") })
        {
            var tx = TxId(await AddOkAsync(l, D(30), "2.0000", appliance: a));
            var run = await OneCurrentAsync(fx, l.Org, a, tx, Annualized);
            Assert.Equal(["unknown", reason, "-", "-"], run[2..6]);
            Assert.Equal(0L, await EmittedAsync(fx, l.Org, Guid.Parse(run[8])));
        }
    }

    [Fact] // REF-19-AC8: Plant 1 annualizing and Plant 2 rolling average: each site stores its own method's run and no appliance has both names
    public async Task REF19_AC8_GivenTwoSitesTwoMethods_WhenPosted_ThenNeverMixed()
    {
        var l = await LeakWorldAsync(fx, "19a8", alsoPlant2: true);
        await MethodOkAsync(l.W, l.W.Plant2, "rolling_average", B);
        await ApproveSetsAsync(l.W, SetCode("84_106", Comfort, "rolling"));
        var south = await LeakApplianceAsync(fx, l.W, "RTU-14 circuit 1", site: l.W.Plant2);
        var tn = TxId(await AddOkAsync(l, D(30), "2.0000"));
        var ts = TxId(await AddOkAsync(l, D(30), "2.0000", appliance: south));
        Assert.Single(await CurrentAsync(fx, l.Org, l.A, tn, Annualized));
        Assert.Single(await CurrentAsync(fx, l.Org, south, ts, Rolling));
        foreach (var a in new[] { l.A, south })
            Assert.Single((await RunsAsync(fx, l.Org, a)).Select(r => Cells(r)[0]).Where(n => n is Annualized or Rolling).Distinct());
    }

    [Fact] // REF-19-AC9: K8 five times gives one row and one run; two same-day additions racing: the second is needs_review (never both first use); Bravo's calculation read is the unknown-id 404; an import actor's post is refused
    public async Task REF19_AC9_GivenReplayRaceBravoImport_WhenPosted_ThenOneSerialized404Refused()
    {
        var l = await LeakWorldAsync(fx, "19a9");
        var op = Guid.NewGuid().ToString();
        var body = AddBody(l.A, l.Type, "3.0000", T(D(30)));
        var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body, op), "K8"));
        for (var i = 0; i < 4; i++) Is(await PostAsync(l.Dana, body, op), HttpStatusCode.OK, "a K8 replay");
        Assert.Equal(1L, await RunCountAsync(fx, l.Org, l.A));
        var tomas = await TomasAsync(fx, l.W);
        Now = T(D(40), 10, 5);
        var race = await Task.WhenAll(PostAsync(l.Dana, AddBody(l.A, l.Type, "2.0000", T(D(40)))), PostAsync(tomas.Client, AddBody(l.A, l.Type, "1.0000", T(D(40), 10, 1))));
        Assert.All(race, r => Is(r, HttpStatusCode.Created, "a racing post"));
        await RecomputeAsync(l.Org); // QA fix after r2_int1: the racing posts commit in either order; the later-occurring run is restated by the recompute job (PEN-09)
        var states = new List<string>();
        foreach (var r in race) states.Add((await RunOfAsync(fx, l, TxId(await R9Calc.OkAsync(r, "race"))))[2]);
        Assert.Equal(1, states.Count(s => s == "needs_review"));
        // Developer fix after r2v_int (F1384): the racing posts commit in either order; when the later-occurring one commits first the recompute adds a
        // superseding run (3 or 4 runs), so the import check compares with the count just before the import, and the current runs stay exactly 3
        var beforeImport = await RunCountAsync(fx, l.Org, l.A);
        Assert.Equal(3L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.calc_run r WHERE r.series_key = @k AND NOT EXISTS (SELECT 1 FROM app.calc_run s WHERE s.supersedes_run_id = r.id)", ("k", "appliance:" + l.A)));
        var bravo = await BravoAsync(fx, "19a9");
        await SameNotFoundAsync(() => CalcReadAsync(bravo.AdminA, Guid.CreateVersion7()), () => CalcReadAsync(bravo.AdminA, tx), "Bravo reads the calculation");
        var import = await R12Rec.InvokeAsync(l.Org, ActorKind.SystemJob, Guid.CreateVersion7(), "import_batch", "RefrigerantTransactionService", "PostAsync", AddBody(l.A, l.Type, "1.0000", T(D(40))));
        Assert.True(Is403(import), "the import actor is refused: " + R12Rec.Show(import));
        Assert.Equal(beforeImport, await RunCountAsync(fx, l.Org, l.A));
    }

    [Fact] // REF-19-AC9 NC1/NC2: Dana posts (201) and reads her calculation (200)
    public async Task NC2_REF19_AC9_GivenOwnAppliance_WhenPostedAndRead_ThenServed()
    {
        var l = await LeakWorldAsync(fx, "19a9n");
        var res = await PostAtAsync(l.Dana, AddBody(l.A, l.Type, "3.0000", T(D(30))));
        Is(res, HttpStatusCode.Created, "NC2");
        await R9Calc.OkAsync(await CalcReadAsync(l.Dana, TxId(await R9Calc.OkAsync(res, "posted"))), "NC1");
    }
}
